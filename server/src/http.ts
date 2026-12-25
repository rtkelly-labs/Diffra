/** What the Worker is given: its bindings, settings and secrets. */
export interface Env {
  DB: D1Database;
  BLOBS: R2Bucket;
  /** The pages of the user interface, when they are deployed with the server. */
  ASSETS?: Fetcher;
  AUDIENCE: string;
  OWNERS: string;
  HISTORY_REFS: string;
  KEEP_COMMITS: string;
  KEEP_CANDIDATE_DAYS: string;
  ISSUERS: string;
  GITHUB_API: string;
  GITLAB_API: string;
  GITHUB_CLIENT_ID?: string;
  GITHUB_CLIENT_SECRET?: string;
  SESSION_KEY?: string;
  GITHUB_WEBHOOK_SECRET?: string;
}

/** An answer that is a problem, as RFC 9457 has it. */
export class Problem extends Error {
  constructor(
    readonly status: number,
    readonly detail: string,
  ) {
    super(detail);
  }

  response(): Response {
    const titles: Record<number, string> = { 400: "Bad request", 401: "Not signed in", 403: "Not allowed", 404: "Not found", 405: "Method not allowed", 413: "Too large", 422: "Not a Diffra document" };
    const headers = new Headers({ "content-type": "application/problem+json", "cache-control": "no-store" });
    if (this.status === 401) {
      headers.set("www-authenticate", "Bearer");
    }
    return new Response(JSON.stringify({ title: titles[this.status] ?? "Error", status: this.status, detail: this.detail }), { status: this.status, headers });
  }
}

/** The one answer for a project that does not exist and for one the caller may not see. */
export const missing = () => new Problem(404, "There is no such project, or you may not see it.");

export function json(body: unknown, init: { status?: number; cache?: string } = {}): Response {
  return new Response(JSON.stringify(body), {
    status: init.status ?? 200,
    headers: { "content-type": "application/json; charset=utf-8", "cache-control": init.cache ?? "private, no-cache" },
  });
}

const maximumBody = 16 * 1024 * 1024;

/** Reads a body, unpacked when it is gzip, and stops as soon as it is too large. */
export async function body(request: Request, maximum = maximumBody): Promise<Uint8Array> {
  if (!request.body) {
    throw new Problem(400, "The request has no body.");
  }
  const encoding = request.headers.get("content-encoding") ?? "identity";
  if (encoding !== "identity" && encoding !== "gzip") {
    throw new Problem(400, "content-encoding must be gzip or left out.");
  }
  const stream = encoding === "gzip" ? request.body.pipeThrough(new DecompressionStream("gzip")) : request.body;
  const parts: Uint8Array[] = [];
  let length = 0;
  try {
    for await (const part of stream as unknown as AsyncIterable<Uint8Array>) {
      length += part.byteLength;
      if (length > maximum) {
        throw new Problem(413, `A document may be at most ${maximum} bytes.`);
      }
      parts.push(part);
    }
  } catch (error) {
    throw error instanceof Problem ? error : new Problem(400, "The body could not be read.");
  }
  const whole = new Uint8Array(length);
  let offset = 0;
  for (const part of parts) {
    whole.set(part, offset);
    offset += part.byteLength;
  }
  return whole;
}

export const hex = (bytes: ArrayBuffer | Uint8Array) => [...new Uint8Array(bytes instanceof Uint8Array ? bytes : new Uint8Array(bytes))].map((byte) => byte.toString(16).padStart(2, "0")).join("");

export const sha256 = async (data: Uint8Array | string) => hex(await crypto.subtle.digest("SHA-256", typeof data === "string" ? new TextEncoder().encode(data) : data));

export function fromBase64Url(text: string): Uint8Array {
  const binary = atob(text.replaceAll("-", "+").replaceAll("_", "/"));
  return Uint8Array.from(binary, (character) => character.charCodeAt(0));
}

export const toBase64Url = (bytes: Uint8Array) => btoa(Array.from(bytes, (byte) => String.fromCharCode(byte)).join("")).replaceAll("+", "-").replaceAll("/", "_").replaceAll("=", "");

/** A whole number from the address, within limits. */
export function whole(url: URL, name: string, usual: number, maximum: number): number {
  const text = url.searchParams.get(name);
  if (text === null) {
    return usual;
  }
  const value = Number(text);
  if (!/^\d{1,9}$/.test(text) || value < 1 || value > maximum) {
    throw new Problem(400, `${name} must be a whole number from 1 to ${maximum}.`);
  }
  return value;
}
