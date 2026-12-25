import type { Project } from "./access";
import { type Env, json, missing, Problem, whole } from "./http";
import { readBlob } from "./ingest";

/** Reading. Every function here is given a project the caller may read. */

const isCommit = (text: string) => /^([0-9a-f]{40}|[0-9a-f]{64})$/.test(text);

interface ResultRow {
  commit_id: string;
  digest: string;
  ref: string;
  pull_request: number | null;
  subject: string | null;
  attention: string;
  findings: number;
  datasets: number;
  run_url: string | null;
  time: number;
}

const columns = "commit_id, digest, ref, pull_request, subject, attention, findings, datasets, run_url, time";

const shown = (row: ResultRow) => ({
  commit: row.commit_id,
  ref: row.ref,
  pullRequest: row.pull_request,
  subject: row.subject,
  attention: row.attention,
  findings: row.findings,
  datasets: row.datasets,
  runUrl: row.run_url,
  time: new Date(row.time).toISOString(),
});

export const describe = (project: Project) => ({ provider: project.provider, name: project.name, public: project.public === 1, updated: new Date(project.updated_at).toISOString() });

// A page ends at a time and a commit, so that new commits do not move the next page.
function after(url: URL): [number, string] {
  const cursor = url.searchParams.get("cursor");
  if (cursor === null) {
    return [Number.MAX_SAFE_INTEGER, ""];
  }
  const found = /^(\d{1,15})-([0-9a-f]{40,64})$/.exec(cursor);
  if (!found) {
    throw new Problem(400, "The cursor is not one this server gave.");
  }
  return [Number(found[1]), found[2]!];
}

export async function commits(project: Project, url: URL, env: Env): Promise<Response> {
  const limit = whole(url, "limit", 50, 200);
  const [time, commit] = after(url);
  const pull = url.searchParams.get("pull");
  if (pull !== null && !/^\d{1,9}$/.test(pull)) {
    throw new Problem(400, "pull must be a number.");
  }
  const where = pull === null ? "history = 1" : "pull_request = ?5";
  const statement = env.DB.prepare(`SELECT ${columns} FROM results WHERE project_id = ?1 AND ${where} AND (time < ?2 OR (time = ?2 AND commit_id > ?3)) ORDER BY time DESC, commit_id LIMIT ?4`);
  const { results } = await (pull === null ? statement.bind(project.id, time, commit, limit + 1) : statement.bind(project.id, time, commit, limit + 1, Number(pull))).all<ResultRow>();
  const page = results.slice(0, limit);
  const last = page.at(-1);
  return json({ commits: page.map(shown), next: results.length > limit && last ? `${last.time}-${last.commit_id}` : null });
}

export async function latest(project: Project, env: Env): Promise<ResultRow | null> {
  return env.DB.prepare(`SELECT ${columns} FROM results WHERE project_id = ? AND history = 1 ORDER BY time DESC, commit_id LIMIT 1`).bind(project.id).first<ResultRow>();
}

/** A stored document, exactly as it was sent. Its address has no version, so a browser checks each time. */
async function stored(project: Project, digest: string | undefined, request: Request, env: Env): Promise<Response> {
  if (!digest) {
    throw missing();
  }
  const etag = `"${digest}"`;
  const headers = { "content-type": "application/json; charset=utf-8", "cache-control": "private, no-cache", etag };
  if (request.headers.get("if-none-match") === etag) {
    return new Response(null, { status: 304, headers });
  }
  const found = await readBlob(project.id, digest, env);
  if (!found) {
    throw missing();
  }
  return new Response(found.body, { headers });
}

export async function result(project: Project, commit: string, request: Request, env: Env): Promise<Response> {
  const row = commit === "latest" ? await latest(project, env) : isCommit(commit) ? await env.DB.prepare("SELECT digest FROM results WHERE project_id = ? AND commit_id = ?").bind(project.id, commit).first<{ digest: string }>() : null;
  return stored(project, row?.digest, request, env);
}

export async function record(project: Project, commit: string, workflow: string, request: Request, env: Env): Promise<Response> {
  const row = isCommit(commit) ? await env.DB.prepare("SELECT digest FROM records WHERE project_id = ? AND commit_id = ? AND workflow = ?").bind(project.id, commit, workflow).first<{ digest: string }>() : null;
  return stored(project, row?.digest, request, env);
}

export async function records(project: Project, url: URL, env: Env): Promise<Response> {
  const commit = url.searchParams.get("commit");
  const limit = whole(url, "limit", 50, 200);
  const statement = commit === null
    ? env.DB.prepare("SELECT commit_id, workflow, digest, subject, time FROM records WHERE project_id = ? AND history = 1 ORDER BY time DESC, commit_id, workflow LIMIT ?").bind(project.id, limit)
    : env.DB.prepare("SELECT commit_id, workflow, digest, subject, time FROM records WHERE project_id = ? AND commit_id = ? ORDER BY workflow LIMIT ?").bind(project.id, commit, limit);
  const { results } = await statement.all<{ commit_id: string; workflow: string; digest: string; subject: string | null; time: number }>();
  return json({ records: results.map((row) => ({ commit: row.commit_id, workflow: row.workflow, digest: `sha256:${row.digest}`, subject: row.subject, time: new Date(row.time).toISOString() })) });
}

/** The series a project has, or the points of those that the address asks for, oldest first. */
export async function series(project: Project, url: URL, env: Env): Promise<Response> {
  const dataset = url.searchParams.get("dataset");
  if (dataset === null) {
    const { results } = await env.DB.prepare("SELECT part, dataset, dimensions, field, COUNT(*) AS points, MAX(time) AS latest FROM points WHERE project_id = ? GROUP BY part, dataset, dimensions, field ORDER BY part, dataset, dimensions, field LIMIT 1000").bind(project.id).all<{ latest: number }>();
    return json({ series: results.map((row) => ({ ...row, latest: new Date(row.latest).toISOString() })) });
  }
  const limit = whole(url, "limit", 100, 1000);
  const { results } = await env.DB.prepare(
    `SELECT part, dataset, dimensions, field, time, commit_id, value FROM (
       SELECT *, ROW_NUMBER() OVER (PARTITION BY part, dimensions, field ORDER BY time DESC, commit_id) AS place FROM points
       WHERE project_id = ?1 AND dataset = ?2 AND (?3 IS NULL OR field = ?3) AND (?4 IS NULL OR part = ?4) AND (?5 IS NULL OR dimensions = ?5))
     WHERE place <= ?6 ORDER BY part, dimensions, field, time, commit_id LIMIT 20000`,
  ).bind(project.id, dataset, url.searchParams.get("field"), url.searchParams.get("part"), url.searchParams.get("dimensions"), limit).all<{ part: string; dataset: string; dimensions: string; field: string; time: number; commit_id: string; value: string }>();
  const found = new Map<string, { part: string; dataset: string; dimensions: string; field: string; points: { commit: string; time: string; value: string }[] }>();
  for (const row of results) {
    const name = JSON.stringify([row.part, row.dimensions, row.field]);
    const line = found.get(name) ?? { part: row.part, dataset: row.dataset, dimensions: row.dimensions, field: row.field, points: [] };
    line.points.push({ commit: row.commit_id, time: new Date(row.time).toISOString(), value: row.value });
    found.set(name, line);
  }
  return json({ series: [...found.values()] });
}

/** Every record of the history, one on each line, oldest first. `diffra history add` reads it. */
export function exported(project: Project, env: Env): Response {
  const encoder = new TextEncoder();
  let place: [number, string, string] = [-1, "", ""];
  let waiting: { time: number; commit_id: string; workflow: string; digest: string }[] = [];
  const stream = new ReadableStream<Uint8Array>({
    async pull(controller) {
      if (waiting.length === 0) {
        waiting = (await env.DB.prepare("SELECT time, commit_id, workflow, digest FROM records WHERE project_id = ?1 AND history = 1 AND (time, commit_id, workflow) > (?2, ?3, ?4) ORDER BY time, commit_id, workflow LIMIT 500").bind(project.id, ...place).all<(typeof waiting)[number]>()).results;
      }
      const row = waiting.shift();
      if (!row) {
        controller.close();
        return;
      }
      place = [row.time, row.commit_id, row.workflow];
      const found = await readBlob(project.id, row.digest, env);
      controller.enqueue(encoder.encode(found ? `${JSON.stringify(await found.json())}\n` : ""));
    },
  });
  return new Response(stream, { headers: { "content-type": "application/x-ndjson", "content-disposition": 'attachment; filename="diffra-history.ndjson"', "cache-control": "private, no-store" } });
}

const escape = (text: string) => text.replace(/[&<>"']/g, (character) => `&#${character.charCodeAt(0)};`);

const levels: Record<string, [string, string]> = { quiet: ["Quiet", "#2f7d4f"], review: ["Worth reviewing", "#9a6700"], act: ["Needs action", "#b3261e"] };

export async function badge(project: Project, shields: boolean, env: Env): Promise<Response> {
  const [label, colour] = levels[(await latest(project, env))?.attention ?? ""] ?? ["no result", "#5c636e"];
  const cache = project.public === 1 ? "public, max-age=300" : "private, no-cache";
  if (shields) {
    return json({ schemaVersion: 1, label: "diffra", message: label, color: colour }, { cache });
  }
  const width = 14 + label.length * 7;
  const svg = `<svg xmlns="http://www.w3.org/2000/svg" width="${48 + width}" height="20" role="img" aria-label="diffra: ${escape(label)}"><title>diffra: ${escape(label)}</title><path fill="#33373f" d="M0 0h48v20H0z"/><path fill="${colour}" d="M48 0h${width}v20H48z"/><g fill="#fff" text-anchor="middle" font-family="Verdana,DejaVu Sans,sans-serif" font-size="11"><text x="24" y="14">diffra</text><text x="${48 + width / 2}" y="14">${escape(label)}</text></g></svg>`;
  return new Response(svg, { headers: { "content-type": "image/svg+xml", "cache-control": cache } });
}

/** What needed a look lately, as an Atom feed. */
export async function feed(project: Project, url: URL, env: Env): Promise<Response> {
  const { results } = await env.DB.prepare(`SELECT ${columns} FROM results WHERE project_id = ? AND history = 1 AND attention <> 'quiet' ORDER BY time DESC, commit_id LIMIT 50`).bind(project.id).all<ResultRow>();
  const page = `${url.origin}/p/${project.provider}/${project.name}`;
  const entries = results.map((row) => `<entry><id>${escape(page)}/${row.commit_id}</id><title>${escape(`${levels[row.attention]?.[0]}: ${row.subject ?? row.commit_id.slice(0, 7)}`)}</title><updated>${new Date(row.time).toISOString()}</updated><link href="${escape(page)}/${row.commit_id}"/><summary>${row.findings} findings in ${row.datasets} datasets</summary></entry>`);
  const updated = new Date(results[0]?.time ?? project.updated_at).toISOString();
  return new Response(`<?xml version="1.0" encoding="utf-8"?>\n<feed xmlns="http://www.w3.org/2005/Atom"><id>${escape(page)}</id><title>Diffra: ${escape(project.name)}</title><updated>${updated}</updated><author><name>Diffra</name></author><link href="${escape(page)}"/>${entries.join("")}</feed>\n`, {
    headers: { "content-type": "application/atom+xml; charset=utf-8", "cache-control": project.public === 1 ? "public, max-age=300" : "private, no-cache" },
  });
}
