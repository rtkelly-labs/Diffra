import openapi from "../openapi.json";
import { callerOf, project, projects } from "./access";
import { type Env, json, missing, Problem } from "./http";
import * as ingest from "./ingest";
import { mcp } from "./mcp";
import * as query from "./query";
import { callback, login, logout, sessionOf } from "./session";
import { retain, webhook } from "./upkeep";

async function route(request: Request, env: Env): Promise<Response> {
  const url = new URL(request.url);
  const path = url.pathname;
  const post = request.method === "POST";
  switch (path) {
    case "/healthz":
      await env.DB.prepare("SELECT 1 FROM projects LIMIT 1").run();
      return json({ ok: true }, { cache: "no-store" });
    case "/api/v1/openapi.json":
      return json(openapi, { cache: "public, max-age=300" });
    case "/api/v1/ingest/records":
      return only(post, () => ingest.record(request, env));
    case "/api/v1/ingest/results":
      return only(post, () => ingest.result(request, env));
    case "/hooks/github":
      return only(post, () => webhook(request, env));
    case "/auth/login":
      return login(request, env);
    case "/auth/callback":
      return callback(request, env);
    case "/auth/logout":
      return only(post, async () => logout());
    case "/mcp":
      return mcp(request, await callerOf(request, env), env);
  }
  if (!path.startsWith("/api/")) {
    return env.ASSETS ? env.ASSETS.fetch(request) : Promise.reject(new Problem(404, "This server has no pages. Its API is described at /api/v1/openapi.json."));
  }
  if (request.method !== "GET" && request.method !== "HEAD") {
    throw new Problem(405, "Only GET is allowed here.");
  }
  if (path === "/api/v1/me") {
    const session = await sessionOf(request, env);
    return json({ login: session?.login ?? null, canSignIn: Boolean(env.GITHUB_CLIENT_ID && env.SESSION_KEY) }, { cache: "no-store" });
  }
  const caller = await callerOf(request, env);
  if (path === "/api/v1/projects") {
    return json({ projects: (await projects(caller, env)).map(query.describe) });
  }

  // /api/v1/projects/{provider}/{name}/-/{what}. A GitLab name can have any number of parts, so "-" ends it.
  const [, provider, encoded, rest] = /^\/api\/v1\/projects\/([a-z]+)\/(.+?)(?:\/-\/(.*))?$/.exec(path) ?? [];
  if (!provider || !encoded) {
    throw missing();
  }
  const found = await project(provider, decode(encoded), caller, env);
  const [what, ...parts] = (rest ?? "").split("/").map(decode);
  switch (what) {
    case "":
      return json(query.describe(found));
    case "commits":
      return query.commits(found, url, env);
    case "results":
      return query.result(found, parts[0] ?? "", request, env);
    case "records":
      return parts.length === 0 ? query.records(found, url, env) : query.record(found, parts[0]!, parts.slice(1).join("/"), request, env);
    case "series":
      return query.series(found, url, env);
    case "export":
      return query.exported(found, env);
    case "badge.svg":
      return query.badge(found, false, env);
    case "badge.json":
      return query.badge(found, true, env);
    case "feed.atom":
      return query.feed(found, url, env);
    default:
      throw missing();
  }
}

function only(allowed: boolean, run: () => Promise<Response>): Promise<Response> {
  return allowed ? run() : Promise.reject(new Problem(405, "Only POST is allowed here."));
}

function decode(text: string): string {
  try {
    return decodeURIComponent(text);
  } catch {
    throw missing();
  }
}

/** Reads may be made from any page, but never with the session: the cookie is not sent to another site's request. */
function finish(request: Request, response: Response): Response {
  const headers = new Headers(response.headers);
  headers.set("x-content-type-options", "nosniff");
  headers.set("referrer-policy", "strict-origin-when-cross-origin");
  if (new URL(request.url).pathname.startsWith("/api/")) {
    headers.set("access-control-allow-origin", "*");
    headers.set("access-control-allow-headers", "authorization");
    headers.append("vary", "authorization, cookie");
    headers.set("content-security-policy", "default-src 'none'; frame-ancestors 'none'; sandbox");
  }
  return new Response(response.body, { status: response.status, statusText: response.statusText, headers });
}

export default {
  async fetch(request, given): Promise<Response> {
    // A token is asked for by the server's own address, so one sent here is no use to another server.
    const env = { ...given, AUDIENCE: given.AUDIENCE || new URL(request.url).origin };
    if (request.method === "OPTIONS") {
      return finish(request, new Response(null, { status: 204, headers: { allow: "GET, POST, OPTIONS" } }));
    }
    try {
      return finish(request, await route(request, env));
    } catch (error) {
      if (error instanceof Problem) {
        return finish(request, error.response());
      }
      console.error(error instanceof Error ? (error.stack ?? error.message) : String(error));
      return finish(request, new Problem(500, "Something went wrong. It is in the server's log.").response());
    }
  },

  async scheduled(_event, env): Promise<void> {
    const gone = await retain(env);
    console.log(`Removed ${gone.records} records, ${gone.results} results and ${gone.blobs} documents.`);
  },
} satisfies ExportedHandler<Env>;
