import { SELF } from "cloudflare:test";
import { beforeEach, describe, expect, it } from "vitest";
import { app, bearer, bindings, commit, get, key, record, result, site, World } from "./world";

let world: World;
beforeEach(async () => {
  world = await World.create();
});

const rows = async (table: string) => (await bindings.DB.prepare(`SELECT * FROM ${table}`).all()).results;

describe("who may send", () => {
  const refused = async (token: string, status = 401) => {
    const answer = await SELF.fetch(`${site}/api/v1/ingest/records`, { method: "POST", body: JSON.stringify(record(1)), headers: bearer(token) });
    expect(answer.status).toBe(status);
    expect(answer.headers.get("content-type")).toBe("application/problem+json");
    expect(await rows("projects")).toEqual([]);
    return (await answer.json<{ detail: string }>()).detail;
  };

  it("needs a token", async () => {
    expect((await SELF.fetch(`${site}/api/v1/ingest/records`, { method: "POST", body: "{}" })).status).toBe(401);
    await refused("ghp_person");
  });

  it("refuses a token that is wrong in any one way", async () => {
    const now = Math.floor(Date.now() / 1000);
    expect(await refused(await world.token({ iss: "https://evil.example.com" }))).toContain("issuer");
    expect(await refused(await world.token({ aud: "other" }))).toContain("audience");
    expect(await refused(await world.token({ exp: now - 120 }))).toContain("expired");
    expect(await refused(await world.token({ nbf: now + 600 }))).toContain("not valid yet");
    expect(await refused(await world.token({ repository_id: undefined }))).toContain("repository_id");
    expect(await refused(await world.token({}, { pair: await key() }))).toContain("signature");
    expect(await refused(await world.token({}, { header: { alg: "none" } }))).toContain("RS256");
    expect(await refused(await world.token({}, { header: { alg: "HS256" } }))).toContain("RS256");
    const [head, , signature] = (await world.token()).split(".");
    const other = (await world.token({ repository_id: "2" })).split(".")[1];
    expect(await refused(`${head}.${other}.${signature}`)).toContain("signature");
  });

  it("does not ask the issuer again for every made-up key", async () => {
    await world.send("records", record(1));
    const before = world.asked.length;
    await SELF.fetch(`${site}/api/v1/ingest/records`, { method: "POST", body: "{}", headers: bearer(await world.token({}, { header: { kid: "made-up" } })) });
    expect(world.asked.length).toBe(before);
  });

  it("refuses an owner that is not listed", async () => {
    expect(await refused(await world.token({ repository_owner_id: "999" }), 403)).toContain("github:999");
  });

  it("lets a run speak only for its own commit", async () => {
    expect((await world.send("records", record(1), { sha: commit(2) })).status).toBe(403);
  });

  it("lets a run speak only for its own workflow", async () => {
    expect((await world.send("records", record(1, { workflow: "release.yml" }))).status).toBe(403);
    expect((await world.send("records", record(1, { workflow: "release.yml" }), { workflow_ref: "acme/app/.github/workflows/release.yml@refs/heads/main" })).status).toBe(201);
  });
});

describe("documents", () => {
  it("are stored once, however often they are sent", async () => {
    const first = await world.send("records", record(1));
    expect(first.status).toBe(201);
    expect(await first.json()).toMatchObject({ history: true, stored: true });
    const second = await world.send("records", record(1));
    expect(second.status).toBe(200);
    expect(await second.json()).toMatchObject({ stored: false });
    expect(await rows("records")).toHaveLength(1);
  });

  it("must be what they say", async () => {
    for (const document of [{ commit: commit(1) }, record(1, { schema: "other" }), record(1, { workflow: "" }), record(1, { entries: {} }), record(1, { time: "never" }), record(1, { time: "2999-01-01T00:00:00Z" })]) {
      expect((await world.send("records", document)).status).toBe(422);
    }
    expect((await world.send("results", result(1, { attention: "fine" }))).status).toBe(422);
    const token = await world.token();
    expect((await SELF.fetch(`${site}/api/v1/ingest/records`, { method: "POST", body: "not json", headers: bearer(token) })).status).toBe(422);
  });

  it("may be packed, and may not unpack to too much", async () => {
    const pack = async (text: string) => new Response(new Blob([text]).stream().pipeThrough(new CompressionStream("gzip"))).arrayBuffer();
    const headers = { ...bearer(await world.token()), "content-encoding": "gzip" };
    expect((await SELF.fetch(`${site}/api/v1/ingest/records`, { method: "POST", body: await pack(JSON.stringify(record(1))), headers })).status).toBe(201);
    expect((await SELF.fetch(`${site}/api/v1/ingest/records`, { method: "POST", body: await pack(" ".repeat(17 * 1024 * 1024)), headers })).status).toBe(413);
  });
});

describe("history and candidates", () => {
  const history = async (claims: Record<string, unknown>) => (await (await world.send("records", record(1), claims)).json<{ history: boolean }>()).history;

  it("only a run on a listed branch that is not a pull request writes history", async () => {
    expect(await history({})).toBe(true);
    for (const claims of [
      { ref: "refs/pull/5/merge", event_name: "pull_request" },
      { ref: "refs/heads/feature" },
      { ref: "refs/tags/main" },
      { ref: "refs/heads/main", event_name: "pull_request_target" },
      { ref: "refs/heads/main", event_name: "issue_comment" },
      { ref: "refs/heads/main", event_name: "workflow_run" },
    ]) {
      expect(await history(claims), JSON.stringify(claims)).toBe(false);
    }
  });

  it("a candidate never takes the place of history, and history takes the place of a candidate", async () => {
    const pull = { ref: "refs/pull/5/merge", event_name: "pull_request" };
    await world.send("results", result(1, { attention: "quiet" }), pull);
    expect(await rows("points")).toEqual([]);
    await world.send("results", result(1));
    expect((await world.send("results", result(1, { attention: "act" }), pull)).status).toBe(200);
    expect(await rows("results")).toMatchObject([{ attention: "review", history: 1 }]);
    expect(await rows("points")).toHaveLength(1);
  });

  it("understands GitLab's token", async () => {
    const claims = { iss: "https://gitlab.com", project_id: "9", namespace_id: "300", project_path: "group/sub/app", project_visibility: "public", ref: "main", ref_type: "branch", ref_path: undefined, pipeline_source: "push" };
    expect(await (await world.send("records", record(1), claims)).json()).toMatchObject({ history: true });
    expect(await (await world.send("records", record(2), { ...claims, ref_path: "refs/merge-requests/4/head", pipeline_source: "merge_request_event" })).json()).toMatchObject({ history: false });
    expect(await (await get("/api/v1/projects/gitlab/group/sub/app")).json()).toMatchObject({ name: "group/sub/app", public: true });
  });
});

describe("a repository's name", () => {
  it("can change without losing its data", async () => {
    await world.send("results", result(1), { repository_visibility: "public" });
    await world.send("results", result(2), { repository: "acme/new", repository_visibility: "public" });
    expect((await (await get("/api/v1/projects/github/acme/new/-/commits")).json<{ commits: unknown[] }>()).commits).toHaveLength(2);
    expect((await get(`${app}/commits`)).status).toBe(404);
  });

  it("does not give a new repository the data of the one that had it", async () => {
    await world.send("results", result(1), { repository_visibility: "public" });
    await world.send("results", result(2), { repository_id: "77", repository_visibility: "public" });
    const { commits } = await (await get(`${app}/commits`)).json<{ commits: { commit: string }[] }>();
    expect(commits.map((row) => row.commit)).toEqual([commit(2)]);
  });
});
