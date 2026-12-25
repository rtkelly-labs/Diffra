import { body, type Env, json, Problem, sha256 } from "./http";
import { type Identity, ownerAllowed, verify, writesHistory } from "./oidc";

/** Takes a record or a result from a run that proves which run it is. Sending the same document again changes nothing. */

const recordSchema = "https://diffra.net/schemas/record-v1.schema.json";
const resultSchema = "https://diffra.net/schemas/result-v1.schema.json";

type Document = Record<string, unknown>;

const text = (value: unknown, maximum = 500): string | null => (typeof value === "string" && value !== "" ? value.slice(0, maximum) : null);
const list = (value: unknown): Document[] => (Array.isArray(value) ? value.filter((item): item is Document => typeof item === "object" && item !== null && !Array.isArray(item)) : []);

async function sender(request: Request, env: Env): Promise<Identity> {
  const token = /^Bearer (\S+)$/i.exec(request.headers.get("authorization") ?? "")?.[1];
  if (!token) {
    throw new Problem(401, "Send the CI host's identity token as a Bearer token.");
  }
  const identity = await verify(token, env);
  if (!ownerAllowed(identity, env)) {
    throw new Problem(403, `This server does not take records from the owner ${identity.provider}:${identity.ownerId}.`);
  }
  return identity;
}

async function document(request: Request, schema: string, identity: Identity): Promise<{ bytes: Uint8Array; value: Document; time: number }> {
  const bytes = await body(request);
  let value: Document;
  try {
    value = JSON.parse(new TextDecoder("utf-8", { fatal: true }).decode(bytes)) as Document;
  } catch {
    throw new Problem(422, "The body is not JSON.");
  }
  if (typeof value !== "object" || value === null || value.schema !== schema) {
    throw new Problem(422, `The document's schema must be ${schema}.`);
  }
  // A run can speak only for the commit its own token names.
  if (value.commit !== identity.commit) {
    throw new Problem(403, "The document is for another commit than the token.");
  }
  const time = Date.parse(String(value.time));
  if (!Number.isFinite(time) || time > Date.now() + 3600_000) {
    throw new Problem(422, "The document's time is missing or in the future.");
  }
  return { bytes, value, time };
}

/** The project, made on the first document. Its name and visibility follow the token. */
async function projectOf(identity: Identity, env: Env): Promise<number> {
  const now = Date.now();
  // A name that moved to another repository: the one that had it keeps its data and gives up the name.
  const [, row] = await env.DB.batch<{ id: number }>([
    env.DB.prepare("UPDATE projects SET name = name || '~' || external_id WHERE provider = ?1 AND name = ?2 COLLATE NOCASE AND external_id <> ?3").bind(identity.provider, identity.repository, identity.repositoryId),
    env.DB.prepare(
      "INSERT INTO projects (provider, external_id, owner_id, name, public, created_at, updated_at) VALUES (?1, ?2, ?3, ?4, ?5, ?6, ?6) ON CONFLICT (provider, external_id) DO UPDATE SET owner_id = ?3, name = ?4, public = ?5, updated_at = ?6 RETURNING id",
    ).bind(identity.provider, identity.repositoryId, identity.ownerId, identity.repository, identity.isPublic ? 1 : 0, now),
  ]);
  return row!.results[0]!.id;
}

const blob = (project: number, digest: string) => `${project}/${digest}.json`;

export const readBlob = (project: number, digest: string, env: Env) => env.BLOBS.get(blob(project, digest));

export async function record(request: Request, env: Env): Promise<Response> {
  const identity = await sender(request, env);
  const { bytes, value, time } = await document(request, recordSchema, identity);
  const workflow = text(value.workflow, 200);
  if (!workflow || !Array.isArray(value.entries)) {
    throw new Problem(422, "A record needs a workflow and entries.");
  }
  if (identity.workflow !== null && identity.workflow !== workflow) {
    throw new Problem(403, `The record is for the workflow '${workflow}', and the token is for '${identity.workflow}'.`);
  }
  const project = await projectOf(identity, env);
  const digest = await sha256(bytes);
  const history = writesHistory(identity, env) ? 1 : 0;
  await env.BLOBS.put(blob(project, digest), bytes, { httpMetadata: { contentType: "application/json" } });

  // A candidate never takes the place of what the history has for the same commit.
  const { meta } = await env.DB.prepare(
    `INSERT INTO records (project_id, commit_id, workflow, digest, history, ref, pull_request, subject, time, received_at) VALUES (?1, ?2, ?3, ?4, ?5, ?6, ?7, ?8, ?9, ?10)
     ON CONFLICT DO UPDATE SET digest = ?4, history = ?5, ref = ?6, pull_request = ?7, subject = ?8, time = ?9, received_at = ?10 WHERE ?5 >= history AND (digest <> ?4 OR history <> ?5)`,
  ).bind(project, identity.commit, workflow, digest, history, identity.ref, identity.pullRequest, text(value.subject), time, Date.now()).run();
  return json({ digest: `sha256:${digest}`, history: history === 1, stored: meta.changes > 0 }, { status: meta.changes > 0 ? 201 : 200, cache: "no-store" });
}

export async function result(request: Request, env: Env): Promise<Response> {
  const identity = await sender(request, env);
  const { bytes, value, time } = await document(request, resultSchema, identity);
  if (!["quiet", "review", "act"].includes(String(value.attention)) || !Array.isArray(value.datasets) || !Array.isArray(value.findings)) {
    throw new Problem(422, "A result needs an attention level, datasets and findings.");
  }
  const project = await projectOf(identity, env);
  const digest = await sha256(bytes);
  const history = writesHistory(identity, env) ? 1 : 0;
  await env.BLOBS.put(blob(project, digest), bytes, { httpMetadata: { contentType: "application/json" } });
  const run = value.run as Document | undefined;
  const address = text(run?.url, 1000);
  const { meta } = await env.DB.prepare(
    `INSERT INTO results (project_id, commit_id, digest, history, ref, pull_request, subject, attention, findings, datasets, run_url, time, received_at) VALUES (?1, ?2, ?3, ?4, ?5, ?6, ?7, ?8, ?9, ?10, ?11, ?12, ?13)
     ON CONFLICT DO UPDATE SET digest = ?3, history = ?4, ref = ?5, pull_request = ?6, subject = ?7, attention = ?8, findings = ?9, datasets = ?10, run_url = ?11, time = ?12, received_at = ?13 WHERE ?4 >= history AND (digest <> ?3 OR history <> ?4)`,
  ).bind(project, identity.commit, digest, history, identity.ref, identity.pullRequest, text(value.subject), value.attention, value.findings.length, value.datasets.length, address?.startsWith("https://") ? address : null, time, Date.now()).run();
  if (history === 1 && meta.changes > 0) {
    await points(project, identity.commit, time, list(value.datasets), env);
  }
  return json({ digest: `sha256:${digest}`, history: history === 1, stored: meta.changes > 0 }, { status: meta.changes > 0 ? 201 : 200, cache: "no-store" });
}

async function points(project: number, commit: string, time: number, datasets: Document[], env: Env): Promise<void> {
  const insert = env.DB.prepare("INSERT OR REPLACE INTO points (project_id, part, dataset, dimensions, field, time, commit_id, value) VALUES (?, ?, ?, ?, ?, ?, ?, ?)");
  const rows = datasets.flatMap((dataset) =>
    list(dataset.totals)
      .filter((total) => /^-?\d+(\.\d+)?$/.test(String(total.after ?? "")))
      .map((total) => insert.bind(project, text(dataset.project) ?? "", text(dataset.name) ?? "", dimensions(dataset.dimensions), text(total.field) ?? "", time, commit, String(total.after).slice(0, 60))),
  );
  await env.DB.batch([env.DB.prepare("DELETE FROM points WHERE project_id = ? AND commit_id = ?").bind(project, commit), ...rows.slice(0, 2000)]);
}

const dimensions = (value: unknown) =>
  Object.entries((value ?? {}) as Document)
    .map(([name, known]) => `${name}=${String(known)}`)
    .sort()
    .join(",")
    .slice(0, 500);
