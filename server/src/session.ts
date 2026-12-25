import { type Env, fromBase64Url, Problem, toBase64Url } from "./http";

/** Signing in with GitHub. The session is one encrypted cookie, so the server stores no credential. */

interface Session {
  token: string;
  login: string;
  expires: number;
}

const cookie = "__Host-diffra";
const stateCookie = "__Host-diffra-state";
const lifetime = 8 * 3600;

async function key(env: Env): Promise<CryptoKey> {
  const bytes = fromBase64Url(env.SESSION_KEY ?? "");
  if (bytes.byteLength !== 32) {
    throw new Problem(404, "Signing in is not set up on this server.");
  }
  return crypto.subtle.importKey("raw", bytes, "AES-GCM", false, ["encrypt", "decrypt"]);
}

async function seal(value: unknown, env: Env): Promise<string> {
  const iv = crypto.getRandomValues(new Uint8Array(12));
  const sealed = await crypto.subtle.encrypt({ name: "AES-GCM", iv }, await key(env), new TextEncoder().encode(JSON.stringify(value)));
  return `${toBase64Url(iv)}.${toBase64Url(new Uint8Array(sealed))}`;
}

async function open<T>(text: string | undefined, env: Env): Promise<T | null> {
  const [iv, sealed] = (text ?? "").split(".");
  if (!iv || !sealed || !env.SESSION_KEY) {
    return null;
  }
  try {
    const bytes = await crypto.subtle.decrypt({ name: "AES-GCM", iv: fromBase64Url(iv) }, await key(env), fromBase64Url(sealed));
    return JSON.parse(new TextDecoder().decode(bytes)) as T;
  } catch {
    return null;
  }
}

const read = (request: Request, name: string) =>
  (request.headers.get("cookie") ?? "")
    .split(/;\s*/)
    .map((pair) => pair.split("=", 2))
    .find(([known]) => known === name)?.[1];

const set = (name: string, value: string, age: number) => `${name}=${value}; Path=/; Max-Age=${age}; HttpOnly; Secure; SameSite=Lax`;

export async function sessionOf(request: Request, env: Env): Promise<Session | null> {
  const session = await open<Session>(read(request, cookie), env);
  return session && session.expires > Date.now() ? session : null;
}

/** Only a path on this server, so that signing in cannot lead somewhere else. */
const local = (path: string | null) => (path && /^\/(?![/\\])[\w\-./?=&%#]*$/.test(path) ? path : "/");

export async function login(request: Request, env: Env): Promise<Response> {
  if (!env.GITHUB_CLIENT_ID || !env.GITHUB_CLIENT_SECRET) {
    throw new Problem(404, "Signing in is not set up on this server.");
  }
  const url = new URL(request.url);
  const state = toBase64Url(crypto.getRandomValues(new Uint8Array(24)));
  const verifier = toBase64Url(crypto.getRandomValues(new Uint8Array(32)));
  const challenge = toBase64Url(new Uint8Array(await crypto.subtle.digest("SHA-256", new TextEncoder().encode(verifier))));
  const next = new URL("https://github.com/login/oauth/authorize");
  next.search = new URLSearchParams({ client_id: env.GITHUB_CLIENT_ID, redirect_uri: `${url.origin}/auth/callback`, state, code_challenge: challenge, code_challenge_method: "S256" }).toString();
  const kept = await seal({ state, verifier, to: local(url.searchParams.get("to")), expires: Date.now() + 600_000 }, env);
  return new Response(null, { status: 302, headers: { location: next.href, "set-cookie": set(stateCookie, kept, 600), "cache-control": "no-store" } });
}

export async function callback(request: Request, env: Env): Promise<Response> {
  const url = new URL(request.url);
  const kept = await open<{ state: string; verifier: string; to: string; expires: number }>(read(request, stateCookie), env);
  if (!kept || kept.expires < Date.now() || kept.state !== url.searchParams.get("state")) {
    throw new Problem(400, "This sign-in was not started here, or took too long. Try again.");
  }
  const answer = await fetch("https://github.com/login/oauth/access_token", {
    method: "POST",
    headers: { accept: "application/json", "content-type": "application/json" },
    body: JSON.stringify({ client_id: env.GITHUB_CLIENT_ID, client_secret: env.GITHUB_CLIENT_SECRET, code: url.searchParams.get("code"), code_verifier: kept.verifier, redirect_uri: `${url.origin}/auth/callback` }),
  });
  const token = answer.ok ? (await answer.json<{ access_token?: string }>()).access_token : undefined;
  const user = token ? await fetch(`${env.GITHUB_API}/user`, { headers: { authorization: `Bearer ${token}`, accept: "application/json", "user-agent": "diffra-server" } }) : undefined;
  if (!token || !user?.ok) {
    throw new Problem(401, "GitHub did not confirm the sign-in.");
  }
  const { login: name } = await user.json<{ login: string }>();
  const headers = new Headers({ location: kept.to, "cache-control": "no-store" });
  headers.append("set-cookie", set(cookie, await seal({ token, login: name, expires: Date.now() + lifetime * 1000 } satisfies Session, env), lifetime));
  headers.append("set-cookie", set(stateCookie, "", 0));
  return new Response(null, { status: 302, headers });
}

export const logout = () => new Response(null, { status: 303, headers: { location: "/", "set-cookie": set(cookie, "", 0), "cache-control": "no-store" } });
