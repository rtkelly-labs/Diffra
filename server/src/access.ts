import { type Env, missing, Problem, sha256 } from "./http";
import { looksLikeToken, verify } from "./oidc";
import { sessionOf } from "./session";

export interface Project {
  id: number;
  provider: string;
  external_id: string;
  name: string;
  public: number;
  updated_at: number;
}

const lifetime = 5 * 60_000;

/** Who is asking: nobody, a run with its CI host's token, or a person with a token of the code host. */
export type Caller = { kind: "nobody" } | { kind: "run"; provider: string; repositoryId: string } | { kind: "person"; provider: "github" | "gitlab"; token: string; subject: string };

export async function callerOf(request: Request, env: Env): Promise<Caller> {
  const header = request.headers.get("authorization");
  if (header !== null) {
    const token = /^Bearer (\S+)$/i.exec(header)?.[1];
    if (!token) {
      throw new Problem(401, "The Authorization header must be a Bearer token.");
    }
    if (looksLikeToken(token)) {
      const identity = await verify(token, env);
      return { kind: "run", provider: identity.provider, repositoryId: identity.repositoryId };
    }
    return person(token.startsWith("glpat-") || token.startsWith("gloas-") ? "gitlab" : "github", token);
  }
  const session = await sessionOf(request, env);
  return session ? person("github", session.token) : { kind: "nobody" };
}

// Only a digest of a credential is ever stored.
async function person(provider: "github" | "gitlab", token: string): Promise<Caller> {
  return { kind: "person", provider, token, subject: await sha256(`permission:${token}`) };
}

/** Whether the caller may read the project. The project's host decides, and its answer is kept for five minutes. */
export async function mayRead(project: Project, caller: Caller, env: Env): Promise<boolean> {
  if (project.public === 1) {
    return true;
  }
  if (caller.kind === "run") {
    return caller.provider === project.provider && caller.repositoryId === project.external_id;
  }
  if (caller.kind !== "person" || caller.provider !== project.provider) {
    return false;
  }
  const kept = await env.DB.prepare("SELECT allowed FROM permissions WHERE subject = ? AND project_id = ? AND expires_at > ?").bind(caller.subject, project.id, Date.now()).first<{ allowed: number }>();
  if (kept) {
    return kept.allowed === 1;
  }
  const address = project.provider === "gitlab" ? `${env.GITLAB_API}/projects/${project.external_id}` : `${env.GITHUB_API}/repositories/${project.external_id}`;
  const answer = await fetch(address, { headers: { authorization: `Bearer ${caller.token}`, accept: "application/json", "user-agent": "diffra-server" }, redirect: "manual", signal: AbortSignal.timeout(10_000) });
  await answer.body?.cancel();
  if (answer.status >= 500 || answer.status === 429) {
    // Not kept: the host did not say no.
    return false;
  }
  await env.DB.prepare("INSERT INTO permissions (subject, project_id, allowed, expires_at) VALUES (?1, ?2, ?3, ?4) ON CONFLICT DO UPDATE SET allowed = ?3, expires_at = ?4")
    .bind(caller.subject, project.id, answer.ok ? 1 : 0, Date.now() + lifetime)
    .run();
  return answer.ok;
}

/** The project the address names, or the same "not found" whether it is missing or hidden. */
export async function project(provider: string, name: string, caller: Caller, env: Env): Promise<Project> {
  const found = await env.DB.prepare("SELECT id, provider, external_id, name, public, updated_at FROM projects WHERE provider = ? AND name = ? COLLATE NOCASE").bind(provider, name).first<Project>();
  if (!found || !(await mayRead(found, caller, env))) {
    throw missing();
  }
  return found;
}

/** Every project the caller may read. Private ones are asked about one by one, so only the latest are looked at. */
export async function projects(caller: Caller, env: Env): Promise<Project[]> {
  const { results } = await env.DB.prepare("SELECT id, provider, external_id, name, public, updated_at FROM projects WHERE public = 1 OR ? ORDER BY public, updated_at DESC LIMIT 200").bind(caller.kind === "nobody" ? 0 : 1).all<Project>();
  let asked = 0;
  const allowed = await Promise.all(results.map((candidate) => candidate.public === 1 || (asked++ < 40 ? mayRead(candidate, caller, env) : false)));
  return results.filter((_, index) => allowed[index]).sort((a, b) => b.updated_at - a.updated_at);
}
