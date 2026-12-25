import { type Env, hex, json, Problem, body } from "./http";

/** Work nobody asks for in a request: old documents go away, and a changed permission is forgotten at once. */

export async function retain(env: Env, now = Date.now()): Promise<{ records: number; results: number; blobs: number }> {
  const oldest = now - Number(env.KEEP_CANDIDATE_DAYS) * 86_400_000;
  const keep = Number(env.KEEP_COMMITS);
  if (!Number.isFinite(oldest) || !(keep >= 1)) {
    throw new Error("KEEP_CANDIDATE_DAYS and KEEP_COMMITS must be numbers.");
  }
  let [records, results, blobs] = [0, 0, 0];
  const { results: projects } = await env.DB.prepare("SELECT id FROM projects").all<{ id: number }>();
  for (const { id } of projects) {
    // The history keeps its newest commits, and a candidate is kept for a number of days.
    const old = (table: string) => `project_id = ?1 AND ((history = 0 AND received_at < ?2) OR (history = 1 AND commit_id NOT IN (SELECT commit_id FROM ${table} WHERE project_id = ?1 AND history = 1 GROUP BY commit_id ORDER BY MAX(time) DESC, commit_id LIMIT ?3)))`;
    const [goneRecords, goneResults] = await env.DB.batch<{ digest: string }>([
      env.DB.prepare(`DELETE FROM records WHERE ${old("records")} RETURNING digest`).bind(id, oldest, keep),
      env.DB.prepare(`DELETE FROM results WHERE ${old("results")} RETURNING digest`).bind(id, oldest, keep),
      env.DB.prepare("DELETE FROM points WHERE project_id = ?1 AND commit_id NOT IN (SELECT commit_id FROM results WHERE project_id = ?1 AND history = 1)").bind(id),
    ]);
    records += goneRecords!.results.length;
    results += goneResults!.results.length;
    blobs += await unused(id, env, now);
  }
  await env.DB.prepare("DELETE FROM permissions WHERE expires_at < ?").bind(now).run();
  return { records, results, blobs };
}

// A document nothing names any more. One stored in the last day may belong to a request that has not finished.
async function unused(project: number, env: Env, now: number): Promise<number> {
  let [count, cursor]: [number, string | undefined] = [0, undefined];
  do {
    const page: R2Objects = await env.BLOBS.list({ prefix: `${project}/`, limit: 500, ...(cursor ? { cursor } : {}) });
    const old = page.objects.filter((object) => object.uploaded.getTime() < now - 86_400_000);
    const digests = old.map((object) => object.key.slice(`${project}/`.length, -".json".length));
    const { results } = await env.DB.prepare("SELECT digest FROM records WHERE project_id = ?1 AND digest IN (SELECT value FROM json_each(?2)) UNION SELECT digest FROM results WHERE project_id = ?1 AND digest IN (SELECT value FROM json_each(?2))").bind(project, JSON.stringify(digests)).all<{ digest: string }>();
    const used = new Set(results.map((row) => row.digest));
    const gone = old.filter((_, index) => !used.has(digests[index]!)).map((object) => object.key);
    if (gone.length > 0) {
      await env.BLOBS.delete(gone);
    }
    count += gone.length;
    cursor = page.truncated ? page.cursor : undefined;
  } while (cursor);
  return count;
}

/** GitHub's webhook. It only ever takes rights away or follows a repository, so losing one is safe. */
export async function webhook(request: Request, env: Env): Promise<Response> {
  if (!env.GITHUB_WEBHOOK_SECRET) {
    throw new Problem(404, "The webhook is not set up on this server.");
  }
  const bytes = await body(request, 25 * 1024 * 1024);
  const key = await crypto.subtle.importKey("raw", new TextEncoder().encode(env.GITHUB_WEBHOOK_SECRET), { name: "HMAC", hash: "SHA-256" }, false, ["sign"]);
  const expected = new TextEncoder().encode(`sha256=${hex(await crypto.subtle.sign("HMAC", key, bytes))}`);
  const given = new TextEncoder().encode(request.headers.get("x-hub-signature-256") ?? "");
  if (given.byteLength !== expected.byteLength || !crypto.subtle.timingSafeEqual(given, expected)) {
    throw new Problem(401, "The signature is wrong.");
  }
  const event = JSON.parse(new TextDecoder().decode(bytes)) as { action?: string; repository?: { id: number; full_name: string; private: boolean } };
  const repository = event.repository;
  if (!repository) {
    // A change of an organisation or a team can touch any project, and permissions are cheap to ask for again.
    await env.DB.prepare("DELETE FROM permissions").run();
    return json({ done: true });
  }
  const id = String(repository.id);
  if (request.headers.get("x-github-event") === "repository" && event.action === "deleted") {
    // The data stays, hidden, until somebody removes it by hand. A webhook does not delete.
    await env.DB.prepare("UPDATE projects SET public = 0 WHERE provider = 'github' AND external_id = ?").bind(id).run();
  } else {
    await env.DB.prepare("UPDATE projects SET public = MIN(public, ?2) WHERE provider = 'github' AND external_id = ?1").bind(id, repository.private ? 0 : 1).run();
  }
  await env.DB.prepare("DELETE FROM permissions WHERE project_id IN (SELECT id FROM projects WHERE provider = 'github' AND external_id = ?)").bind(id).run();
  return json({ done: true });
}
