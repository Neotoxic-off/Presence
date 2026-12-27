import { type NextRequest, NextResponse } from "next/server";

import { isBoolean, isRecord, isString } from "@/lib/json-guards";
import { clientAddressOf, SESSION_COOKIE, sessionCookieOptions } from "@/lib/session";
import { SETUP_COOKIE, SETUP_DONE } from "@/lib/setup";

const TOO_MANY = "Too many failed attempts, try again later";
const FAILED = "Sign-in failed";

function backendUrl(): string {
  return process.env["BACKEND_URL"] ?? "http://localhost:1011";
}

function errorOf(body: unknown): string {
  return isRecord(body) && isString(body["error"]) && body["error"] !== "" ? body["error"] : FAILED;
}

/**
 * Posts the credentials to a backend route that answers `{ token }` (login,
 * bootstrap) and turns the token into the HttpOnly session cookie: the token
 * never reaches the page's scripts.
 */
export async function signInThrough(
  request: NextRequest,
  backendPath: string,
  credentials: Record<string, string>,
): Promise<Response> {
  let response: Response;
  try {
    // Headers built from scratch: an incoming X-Presence-Client-Ip is never forwarded.
    response = await fetch(`${backendUrl()}${backendPath}`, {
      method: "POST",
      headers: {
        "Content-Type": "application/json",
        "X-Presence-Client-Ip": clientAddressOf(request.headers),
        // The new session's label in Settings → Signed in.
        ...userAgentOf(request.headers),
      },
      body: JSON.stringify(credentials),
      cache: "no-store",
    });
  } catch {
    return Response.json({ error: "Backend unreachable" }, { status: 502 });
  }

  const body: unknown = await response.json().catch(() => null);
  if (response.status === 429) {
    return Response.json({ error: TOO_MANY }, { status: 429 });
  }
  const token = response.ok && isRecord(body) && isString(body["token"]) ? body["token"] : null;
  if (token === null) {
    return Response.json({ error: errorOf(body) }, { status: response.ok ? 401 : response.status });
  }

  const mustChangePassword =
    isRecord(body) && isBoolean(body["mustChangePassword"]) && body["mustChangePassword"];
  const cookieOptions = sessionCookieOptions(request.headers.get("x-forwarded-proto"));
  const reply = NextResponse.json({ ok: true, mustChangePassword });
  reply.cookies.set(SESSION_COOKIE, token, cookieOptions);
  // Set here so the first page after sign-in is already the right one (dashboard or wizard).
  if (await isSetupDone(token)) {
    reply.cookies.set(SETUP_COOKIE, SETUP_DONE, { ...cookieOptions, httpOnly: false });
  } else {
    reply.cookies.delete(SETUP_COOKIE);
  }
  return reply;
}

/** False when the backend cannot say: the setup page then reads the state itself and catches up. */
async function isSetupDone(token: string): Promise<boolean> {
  try {
    const response = await fetch(`${backendUrl()}/api/setup`, {
      headers: { "X-Session-Token": token },
      cache: "no-store",
    });
    const body: unknown = response.ok ? await response.json() : null;
    return isRecord(body) && isString(body["completedAt"]);
  } catch {
    return false;
  }
}

/** A few short fields: far above any real sign-in, far below what could exhaust memory. */
export const MAX_SIGN_IN_BODY_BYTES = 8 * 1024;

/** Returned by fieldsOf when the body is over MAX_SIGN_IN_BODY_BYTES. */
export const BODY_TOO_LARGE = "body too large";

export function bodyTooLarge(): Response {
  return Response.json({ error: "Request too large" }, { status: 413 });
}

/**
 * The string fields of a JSON body, each within its length bounds; null when
 * any is missing or out of bounds, BODY_TOO_LARGE past MAX_SIGN_IN_BODY_BYTES.
 */
export async function fieldsOf(
  request: NextRequest,
  bounds: Readonly<Record<string, readonly [number, number]>>,
): Promise<Record<string, string> | typeof BODY_TOO_LARGE | null> {
  const text = await textUpTo(request, MAX_SIGN_IN_BODY_BYTES);
  if (text === null) return BODY_TOO_LARGE;
  const body: unknown = parseJson(text);
  if (!isRecord(body)) return null;
  const fields: Record<string, string> = {};
  for (const [name, [min, max]] of Object.entries(bounds)) {
    const value = body[name];
    if (!isString(value) || value.length < min || value.length > max) return null;
    fields[name] = value;
  }
  return fields;
}

/** The body as text, or null once it passes `maxBytes`: never holds more than that in memory. */
async function textUpTo(request: Request, maxBytes: number): Promise<string | null> {
  if (request.body === null) return "";
  const reader = request.body.getReader();
  const chunks: Uint8Array[] = [];
  let size = 0;
  for (let read = await reader.read(); !read.done; read = await reader.read()) {
    size += read.value.byteLength;
    if (size > maxBytes) {
      await reader.cancel();
      return null;
    }
    chunks.push(read.value);
  }
  return Buffer.concat(chunks).toString("utf8");
}

function parseJson(text: string): unknown {
  try {
    return JSON.parse(text) as unknown;
  } catch {
    // JSON.parse has no non-throwing form; only a SyntaxError can land here.
    return null;
  }
}

function userAgentOf(headers: Headers): Record<string, string> {
  const agent = headers.get("user-agent");
  return agent ? { "User-Agent": agent } : {};
}
