import { SELF } from "cloudflare:test";
import { beforeEach, describe, expect, it } from "vitest";
import openapi from "../openapi.json";
import { retain } from "../src/upkeep";
import { hex } from "../src/http";
import { app, bearer, bindings, commit, get, record, result, site, World } from "./world";

let world: World;
beforeEach(async () => {
  world = await World.create();
});

const open = { repository_visibility: "public" };

describe("who may read", () => {
  it("anybody reads a public project", async () => {
    await world.send("results", result(1), open);
    expect((await get(`${app}/commits`)).status).toBe(200);
  });

  it("a hidden project looks exactly like a missing one", async () => {
    await world.send("results", result(1));
    const ask = async (path: string, headers = {}) => {
      const answer = await get(path, headers);
      return [answer.status, await answer.text()];
    };
    for (const headers of [{}, bearer("ghp_stranger")]) {
      expect(await ask(`${app}/commits`, headers)).toEqual(await ask("/api/v1/projects/github/no/such/-/commits", headers));
    }
    for (const what of ["results/latest", "records", "series", "export", "badge.svg", "badge.json", "feed.atom"]) {
      expect((await get(`${app}/${what}`)).status, what).toBe(404);
    }
    expect(await (await get("/api/v1/projects")).json()).toEqual({ projects: [] });
  });

  it("a person reads what the code host lets them read, and it is asked once", async () => {
    await world.send("results", result(1));
    world.readers.set("ghp_member", ["1"]);
    const before = world.asked.length;
    expect((await get(`${app}/commits`, bearer("ghp_member"))).status).toBe(200);
    expect((await get(`${app}/commits`, bearer("ghp_member"))).status).toBe(200);
    expect(world.asked.slice(before)).toEqual(["GET https://api.github.com/repositories/1"]);
    expect((await (await get("/api/v1/projects", bearer("ghp_member"))).json<{ projects: unknown[] }>()).projects).toHaveLength(1);
    expect(JSON.stringify((await bindings.DB.prepare("SELECT * FROM permissions").all()).results)).not.toContain("ghp_member");
  });

  it("a person who lost access is refused when the time is up or the webhook says so", async () => {
    await world.send("results", result(1));
    world.readers.set("ghp_member", ["1"]);
    await get(`${app}/commits`, bearer("ghp_member"));
    world.readers.clear();
    const body = JSON.stringify({ action: "removed", repository: { id: 1, full_name: "acme/app", private: true } });
    const secret = await crypto.subtle.importKey("raw", new TextEncoder().encode("hook-secret"), { name: "HMAC", hash: "SHA-256" }, false, ["sign"]);
    const signature = `sha256=${hex(await crypto.subtle.sign("HMAC", secret, new TextEncoder().encode(body)))}`;
    const hook = (given: string) => SELF.fetch(`${site}/hooks/github`, { method: "POST", body, headers: { "x-github-event": "member", "x-hub-signature-256": given } });
    expect((await hook("sha256=00")).status).toBe(401);
    expect((await get(`${app}/commits`, bearer("ghp_member"))).status).toBe(200);
    expect((await hook(signature)).status).toBe(200);
    expect((await get(`${app}/commits`, bearer("ghp_member"))).status).toBe(404);
  });

  it("a run reads its own project and no other", async () => {
    await world.send("results", result(1));
    expect((await get(`${app}/commits`, bearer(await world.token()))).status).toBe(200);
    expect((await get(`${app}/commits`, bearer(await world.token({ repository_id: "2" })))).status).toBe(404);
  });

  it("a GitLab token is not sent to GitHub", async () => {
    await world.send("results", result(1));
    const before = world.asked.length;
    expect((await get(`${app}/commits`, bearer("glpat-x"))).status).toBe(404);
    expect(world.asked.length).toBe(before);
  });
});

describe("signing in", () => {
  const cookies = (answer: Response) => answer.headers.getSetCookie().map((line) => line.split(";")[0]).join("; ");

  it("keeps the token only in the browser, encrypted", async () => {
    await world.send("results", result(1));
    world.readers.set("ghu_person", ["1"]);
    const start = await get("/auth/login?to=/p/github/acme/app");
    const state = new URL(start.headers.get("location")!).searchParams.get("state");
    expect((await get("/auth/callback?code=good&state=other", { cookie: cookies(start) })).status).toBe(400);
    expect((await get(`/auth/callback?code=good&state=${state}`)).status).toBe(400);
    expect((await get(`/auth/callback?code=bad&state=${state}`, { cookie: cookies(start) })).status).toBe(401);
    const done = await get(`/auth/callback?code=good&state=${state}`, { cookie: cookies(start) });
    expect(done.headers.get("location")).toBe("/p/github/acme/app");
    expect(done.headers.getSetCookie()[0]).toMatch(/HttpOnly; Secure; SameSite=Lax$/);
    expect(cookies(done)).not.toContain("ghu_person");
    expect((await get(`${app}/commits`, { cookie: cookies(done) })).status).toBe(200);
    expect(await (await get("/api/v1/me", { cookie: cookies(done) })).json()).toEqual({ login: "octocat", canSignIn: true });
    expect((await get(`${app}/commits`, { cookie: `${cookies(done).slice(0, -30)}` })).status).toBe(404);
  });

  it("leads only to a page here", async () => {
    for (const to of ["//evil.example.com", "https://evil.example.com", "/\\evil.example.com"]) {
      const start = await get(`/auth/login?to=${encodeURIComponent(to)}`);
      const state = new URL(start.headers.get("location")!).searchParams.get("state");
      expect((await get(`/auth/callback?code=good&state=${state}`, { cookie: cookies(start) })).headers.get("location")).toBe("/");
    }
  });
});

describe("what is read", () => {
  beforeEach(async () => {
    for (const number of [1, 2, 3]) {
      await world.send("records", record(number), open);
      await world.send("results", result(number), open);
    }
    await world.send("results", result(9), { ...open, ref: "refs/pull/5/merge", event_name: "pull_request" });
  });

  it("commits come newest first, in pages, without candidates", async () => {
    const first = await (await get(`${app}/commits?limit=2`)).json<{ commits: { commit: string }[]; next: string }>();
    expect(first.commits.map((row) => row.commit)).toEqual([commit(3), commit(2)]);
    const second = await (await get(`${app}/commits?limit=2&cursor=${first.next}`)).json();
    expect(second).toMatchObject({ commits: [{ commit: commit(1), subject: "commit 1", attention: "review" }], next: null });
    expect(await (await get(`${app}/commits?pull=5`)).json()).toMatchObject({ commits: [{ commit: commit(9), pullRequest: 5 }] });
    for (const bad of ["limit=0", "limit=x", "limit=201", "cursor=x", "pull=x"]) {
      expect((await get(`${app}/commits?${bad}`)).status, bad).toBe(400);
    }
  });

  it("a document comes back exactly, and only once to a browser that has it", async () => {
    const answer = await get(`${app}/results/latest`);
    expect(await answer.json()).toEqual(result(3));
    expect((await get(`${app}/results/latest`, { "if-none-match": answer.headers.get("etag")! })).status).toBe(304);
    expect(await (await get(`${app}/records/${commit(2)}/ci.yml`)).json()).toEqual(record(2));
    expect((await get(`${app}/records/${commit(2)}/other.yml`)).status).toBe(404);
  });

  it("a series is in order of time", async () => {
    expect(await (await get(`${app}/series`)).json()).toMatchObject({ series: [{ part: "main", dataset: "size", dimensions: "os=linux", field: "value", points: 3 }] });
    const { series } = await (await get(`${app}/series?dataset=size&limit=2`)).json<{ series: { points: { value: string }[] }[] }>();
    expect(series[0]!.points.map((point) => point.value)).toEqual(["3", "4.5"]);
    expect(await (await get(`${app}/series?dataset=none`)).json()).toEqual({ series: [] });
  });

  it("the export has every record of the history, oldest first", async () => {
    const lines = (await (await get(`${app}/export`)).text()).trim().split("\n").map((line) => JSON.parse(line) as { commit: string });
    expect(lines.map((line) => line.commit)).toEqual([commit(1), commit(2), commit(3)]);
  });

  it("badges and the feed", async () => {
    expect(await (await get(`${app}/badge.svg`)).text()).toContain("Worth reviewing");
    expect(await (await get(`${app}/badge.json`)).json()).toMatchObject({ schemaVersion: 1, message: "Worth reviewing" });
    await world.send("results", result(4, { subject: "<script>&" }), open);
    const feed = await (await get(`${app}/feed.atom`)).text();
    expect(feed).toContain("&#60;script&#62;&#38;");
    expect(feed).not.toContain("<script>");
  });

  it("an agent can ask over MCP", async () => {
    const ask = async (method: string, params: unknown) => (await SELF.fetch(`${site}/mcp`, { method: "POST", body: JSON.stringify({ jsonrpc: "2.0", id: 1, method, params }) })).json<{ result: { content: { text: string }[]; isError?: boolean; tools: unknown[] } }>();
    expect((await ask("tools/list", {})).result.tools).toHaveLength(4);
    const findings = await ask("tools/call", { name: "findings", arguments: { project: "acme/app" } });
    expect(JSON.parse(findings.result.content[0]!.text)).toMatchObject({ commit: commit(3), total: 1, findings: [{ dataset: "size" }] });
    expect((await ask("tools/call", { name: "findings", arguments: { project: "no/such" } })).result.isError).toBe(true);
    for (const [name, given] of [["projects", {}], ["commits", { project: "acme/app", pull: 5 }], ["series", { project: "acme/app", dataset: "size" }]] as const) {
      expect((await ask("tools/call", { name, arguments: given })).result.isError, name).toBeUndefined();
    }
  });

  it("retention keeps the newest history and young candidates", async () => {
    const soon = Date.now() + 2 * 86_400_000;
    expect(await retain(bindings, soon)).toEqual({ records: 1, results: 1, blobs: 2 });
    expect((await get(`${app}/results/${commit(1)}`)).status).toBe(404);
    expect((await get(`${app}/results/${commit(3)}`)).status).toBe(200);
    expect((await get(`${app}/results/${commit(9)}`)).status).toBe(200);
    expect(await retain(bindings, Date.now() + 40 * 86_400_000)).toEqual({ records: 0, results: 1, blobs: 1 });
    expect((await get(`${app}/results/${commit(9)}`)).status).toBe(404);
  });
});

describe("the interface", () => {
  it("answers every path of its description", async () => {
    await world.send("results", result(1), open);
    await world.send("records", record(1), open);
    for (const [path, operations] of Object.entries(openapi.paths)) {
      const address = path.replace("{provider}", "github").replace("{name}", "acme/app").replace("{commit}", commit(1)).replace("{workflow}", "ci.yml");
      const answer = await get(address);
      await answer.body?.cancel();
      expect(answer.status, path).toBe("get" in operations ? 200 : 405);
    }
  });

  it("sends safe headers and no session to other sites", async () => {
    const answer = await get("/api/v1/projects");
    expect(answer.headers.get("access-control-allow-origin")).toBe("*");
    expect(answer.headers.get("access-control-allow-credentials")).toBeNull();
    expect(answer.headers.get("content-security-policy")).toContain("default-src 'none'");
    expect((await get("/api/v1/projects/github/%E0%A4%A")).status).toBe(404);
    expect((await get("/healthz")).status).toBe(200);
  });
});
