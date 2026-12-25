import { env, SELF } from "cloudflare:test";
import { vi } from "vitest";
import { type Env, toBase64Url } from "../src/http";
import { forgetKeys } from "../src/oidc";

export const bindings = env as unknown as Env;
export const site = "https://diffra.example.com";
export const commit = (number: number) => number.toString(16).padStart(40, "0");

type Claims = Record<string, unknown>;

/** Stands in for the CI hosts and code hosts: it signs tokens and says who may read which repository. */
export class World {
  readonly asked: string[] = [];
  readonly readers = new Map<string, string[]>();
  jwks: { kid: string; [name: string]: unknown }[] = [];
  private pair!: CryptoKeyPair;

  static async create(): Promise<World> {
    const world = new World();
    world.pair = await key();
    world.jwks = [await publicOf(world.pair, "one")];
    forgetKeys();
    for (const table of ["points", "records", "results", "permissions", "projects"]) {
      await bindings.DB.prepare(`DELETE FROM ${table}`).run();
    }
    vi.spyOn(globalThis, "fetch").mockImplementation(async (input, init) => world.answer(new Request(input as RequestInfo, init as RequestInit)));
    return world;
  }

  private async answer(request: Request): Promise<Response> {
    this.asked.push(`${request.method} ${request.url}`);
    const url = new URL(request.url);
    if (url.pathname === "/.well-known/openid-configuration") {
      return Response.json({ jwks_uri: `${url.origin}/keys` });
    }
    if (url.pathname === "/keys") {
      return Response.json({ keys: this.jwks });
    }
    if (url.pathname === "/login/oauth/access_token") {
      const { code, code_verifier } = await request.json<{ code: string; code_verifier: string }>();
      return Response.json(code === "good" && code_verifier ? { access_token: "ghu_person" } : { error: "bad_verification_code" });
    }
    if (url.pathname === "/user") {
      return Response.json({ login: "octocat" });
    }
    const repository = /^\/(?:repositories|api\/v4\/projects)\/(\d+)$/.exec(url.pathname)?.[1];
    const token = request.headers.get("authorization")?.slice("Bearer ".length) ?? "";
    return repository && this.readers.get(token)?.includes(repository) ? Response.json({ id: Number(repository) }) : Response.json({}, { status: 404 });
  }

  async token(claims: Claims = {}, options: { header?: Claims; pair?: CryptoKeyPair } = {}): Promise<string> {
    const now = Math.floor(Date.now() / 1000);
    const encode = (value: unknown) => toBase64Url(new TextEncoder().encode(JSON.stringify(value)));
    const text = `${encode({ alg: "RS256", kid: "one", typ: "JWT", ...options.header })}.${encode({
      iss: "https://token.actions.githubusercontent.com", aud: site, iat: now, nbf: now, exp: now + 300,
      repository: "acme/app", repository_id: "1", repository_owner_id: "100", repository_visibility: "private",
      ref: "refs/heads/main", sha: commit(1), event_name: "push", workflow_ref: "acme/app/.github/workflows/ci.yml@refs/heads/main", ...claims,
    })}`;
    const signature = await crypto.subtle.sign("RSASSA-PKCS1-v1_5", (options.pair ?? this.pair).privateKey, new TextEncoder().encode(text));
    return `${text}.${toBase64Url(new Uint8Array(signature))}`;
  }

  /** Sends a document as the run that the claims describe. */
  async send(kind: "records" | "results", document: Claims, claims: Claims = {}): Promise<Response> {
    return SELF.fetch(`${site}/api/v1/ingest/${kind}`, { method: "POST", body: JSON.stringify(document), headers: { authorization: `Bearer ${await this.token({ sha: document.commit, ...claims })}` } });
  }
}

export const key = () => crypto.subtle.generateKey({ name: "RSASSA-PKCS1-v1_5", modulusLength: 2048, publicExponent: new Uint8Array([1, 0, 1]), hash: "SHA-256" }, true, ["sign", "verify"]) as Promise<CryptoKeyPair>;

export const publicOf = async (pair: CryptoKeyPair, kid: string) => ({ ...((await crypto.subtle.exportKey("jwk", pair.publicKey)) as JsonWebKey), kid, use: "sig" });

const time = (number: number) => new Date(Date.UTC(2026, 0, 1, number)).toISOString();

export const record = (number: number, more: Claims = {}) => ({ schema: "https://diffra.net/schemas/record-v1.schema.json", commit: commit(number), workflow: "ci.yml", time: time(number), parents: [], findings: [], entries: [], subject: `commit ${number}`, ...more });

export const result = (number: number, more: Claims = {}) => ({
  schema: "https://diffra.net/schemas/result-v1.schema.json",
  commit: commit(number),
  point: { kind: "parent", commit: commit(number - 1), distance: 0 },
  window: { commits: 1, recorded: 1 },
  time: time(number),
  subject: `commit ${number}`,
  attention: "review",
  findings: [{ id: "f", status: "warn", kind: "change", summary: "1 → 2", project: "main", dataset: "size", dimensions: {} }],
  existing: [],
  datasets: [{ project: "main", name: "size", type: "count", state: "compared", dimensions: { os: "linux" }, totals: [{ field: "value", after: String(number * 1.5), summary: "", changed: true }] }],
  ...more,
});

export const get = (path: string, headers: Record<string, string> = {}) => SELF.fetch(`${site}${path}`, { headers, redirect: "manual" });
export const app = "/api/v1/projects/github/acme/app/-";
export const bearer = (token: string) => ({ authorization: `Bearer ${token}` });
