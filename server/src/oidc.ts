import { type Env, fromBase64Url, Problem } from "./http";

/** Which run is speaking, as its CI host signed it. Ids are used for every decision, and names only for display. */
export interface Identity {
  provider: string;
  repositoryId: string;
  ownerId: string;
  repository: string;
  isPublic: boolean;
  commit: string;
  ref: string;
  event: string;
  pullRequest: number | null;
  /** The workflow's file, when the token names it. */
  workflow: string | null;
}

interface Key {
  kid: string;
  key: CryptoKey;
}

const lifetime = 10 * 60_000;
const keys = new Map<string, { read: number; keys: Key[] }>();

/** Forgets the keys. Tests use it. */
export const forgetKeys = () => keys.clear();

async function read(url: string): Promise<Record<string, unknown>> {
  const answer = await fetch(url, { headers: { accept: "application/json", "user-agent": "diffra-server" }, redirect: "manual", signal: AbortSignal.timeout(10_000) });
  if (!answer.ok) {
    throw new Problem(401, "The token's issuer did not give its keys.");
  }
  return answer.json();
}

async function keysOf(issuer: string, kid: string): Promise<CryptoKey> {
  const known = keys.get(issuer);
  const found = known?.keys.find((key) => key.kid === kid);
  if (known && found && Date.now() - known.read < lifetime) {
    return found.key;
  }
  // An unknown key id asks again at most once a minute, so made-up tokens cannot make the server call its issuer.
  if (known && !found && Date.now() - known.read < 60_000) {
    throw new Problem(401, "The token is signed with an unknown key.");
  }
  const address = String((await read(`${issuer}/.well-known/openid-configuration`)).jwks_uri);
  if (new URL(address).origin !== new URL(issuer).origin) {
    throw new Problem(401, "The issuer's keys are at another address.");
  }
  const set = (await read(address)).keys as (JsonWebKey & { kid?: string })[];
  const next: Key[] = [];
  for (const key of set.filter((candidate) => candidate.kty === "RSA" && candidate.kid)) {
    next.push({ kid: key.kid!, key: await crypto.subtle.importKey("jwk", key, { name: "RSASSA-PKCS1-v1_5", hash: "SHA-256" }, false, ["verify"]) });
  }
  keys.set(issuer, { read: Date.now(), keys: next });
  const fresh = next.find((key) => key.kid === kid);
  if (!fresh) {
    throw new Problem(401, "The token is signed with an unknown key.");
  }
  return fresh.key;
}

function part(text: string | undefined): Record<string, unknown> {
  try {
    const value: unknown = JSON.parse(new TextDecoder().decode(fromBase64Url(text ?? "")));
    if (value && typeof value === "object" && !Array.isArray(value)) {
      return value as Record<string, unknown>;
    }
  } catch {
    // Falls through to the same answer as any other bad token.
  }
  throw new Problem(401, "The token is not a JSON Web Token.");
}

export const looksLikeToken = (token: string) => /^[\w-]+\.[\w-]+\.[\w-]+$/.test(token) && token.startsWith("ey");

/** Checks a CI host's identity token and says which run it is for. */
export async function verify(token: string, env: Env): Promise<Identity> {
  const [head, payload, signature] = token.split(".");
  const header = part(head);
  const claims = part(payload);
  const issuer = env.ISSUERS.split(/\s+/).map((pair) => pair.split("=", 2) as [string, string]).find(([, address]) => address === claims.iss);
  if (!issuer) {
    throw new Problem(401, "The token's issuer is not one this server trusts.");
  }
  // The algorithm is the server's choice and not the token's.
  if (header.alg !== "RS256" || typeof header.kid !== "string") {
    throw new Problem(401, "The token must be signed with RS256.");
  }
  const key = await keysOf(issuer[1], header.kid);
  let signed: Uint8Array;
  try {
    signed = fromBase64Url(signature ?? "");
  } catch {
    throw new Problem(401, "The token is not a JSON Web Token.");
  }
  if (!(await crypto.subtle.verify("RSASSA-PKCS1-v1_5", key, signed, new TextEncoder().encode(`${head}.${payload}`)))) {
    throw new Problem(401, "The token's signature is wrong.");
  }
  const now = Date.now() / 1000;
  const slack = 60;
  if (typeof claims.exp !== "number" || claims.exp < now - slack || (typeof claims.nbf === "number" && claims.nbf > now + slack)) {
    throw new Problem(401, "The token has expired or is not valid yet.");
  }
  if (!(Array.isArray(claims.aud) ? claims.aud : [claims.aud]).includes(env.AUDIENCE)) {
    throw new Problem(401, `The token is for another audience. Ask for '${env.AUDIENCE}'.`);
  }
  return issuer[0] === "gitlab" ? gitlab(claims) : github(issuer[0], claims);
}

function need(claims: Record<string, unknown>, name: string): string {
  const value = claims[name];
  if ((typeof value !== "string" && typeof value !== "number") || value === "") {
    throw new Problem(401, `The token has no ${name}.`);
  }
  return String(value);
}

function github(provider: string, claims: Record<string, unknown>): Identity {
  const ref = need(claims, "ref");
  const pull = /^refs\/pull\/(\d+)\//.exec(ref);
  return {
    provider,
    repositoryId: need(claims, "repository_id"),
    ownerId: need(claims, "repository_owner_id"),
    repository: need(claims, "repository"),
    isPublic: claims.repository_visibility === "public",
    commit: need(claims, "sha"),
    ref,
    event: need(claims, "event_name"),
    pullRequest: pull ? Number(pull[1]) : null,
    // owner/name/.github/workflows/ci.yml@refs/heads/main
    workflow: need(claims, "workflow_ref").split("@")[0]!.split("/").at(-1)!,
  };
}

function gitlab(claims: Record<string, unknown>): Identity {
  const ref = String(claims.ref_path ?? `${claims.ref_type === "tag" ? "refs/tags" : "refs/heads"}/${need(claims, "ref")}`);
  const pull = /^refs\/merge-requests\/(\d+)\//.exec(ref);
  return {
    provider: "gitlab",
    repositoryId: need(claims, "project_id"),
    ownerId: need(claims, "namespace_id"),
    repository: need(claims, "project_path"),
    isPublic: claims.project_visibility === "public",
    commit: need(claims, "sha"),
    ref,
    event: need(claims, "pipeline_source"),
    pullRequest: pull ? Number(pull[1]) : null,
    workflow: null,
  };
}

/**
 * Whether this run may write history. A pull request's run executes code nobody has merged, so what it says is only
 * ever a candidate, whichever ref it names.
 */
export function writesHistory(identity: Identity, env: Env): boolean {
  const events = ["push", "schedule", "workflow_dispatch", "web", "api", "trigger"];
  return identity.pullRequest === null && events.includes(identity.event) && env.HISTORY_REFS.split(/\s+/).some((pattern) => pattern !== "" && matches(pattern, identity.ref));
}

function matches(pattern: string, ref: string): boolean {
  return pattern.endsWith("/*") ? ref.startsWith(pattern.slice(0, -1)) && ref.length > pattern.length - 1 : pattern === ref;
}

export function ownerAllowed(identity: Identity, env: Env): boolean {
  const owners = env.OWNERS.split(/\s+/);
  return owners.includes("*") || owners.includes(`${identity.provider}:${identity.ownerId}`);
}
