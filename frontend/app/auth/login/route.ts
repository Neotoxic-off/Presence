import { type NextRequest, NextResponse } from "next/server";

import { isRecord, isString } from "@/lib/json-guards";
import { guardHeadersOf, isRequestAllowed } from "@/lib/request-guard";
import { clientAddressOf, SESSION_COOKIE, sessionCookieOptions } from "@/lib/session";
import { SETUP_COOKIE, SETUP_DONE } from "@/lib/setup";

const BACKEND_URL = process.env["BACKEND_URL"] ?? "http://localhost:1011";
// Printable ASCII only: the key travels as an HTTP header.
const KEY_FORMAT = /^[\x20-\x7e]{1,1024}$/;

function tokenOf(body: unknown): string | null {
  return typeof body === "object" &&
    body !== null &&
    "token" in body &&
    typeof body.token === "string"
    ? body.token
    : null;
}

export async function POST(request: NextRequest): Promise<Response> {
  if (!isRequestAllowed(request.method, guardHeadersOf(request.headers))) {
    return Response.json({ error: "Forbidden origin" }, { status: 403 });
  }

  const body: unknown = await request.json().catch(() => null);
  const key: unknown = typeof body === "object" && body !== null && "key" in body ? body.key : null;

  if (typeof key !== "string" || !KEY_FORMAT.test(key)) {
    return Response.json({ error: "Admin key is missing or malformed" }, { status: 400 });
  }

  let response: Response;
  try {
    // Headers built from scratch: an incoming X-Presence-Client-Ip is never forwarded.
    response = await fetch(`${BACKEND_URL}/api/auth/login`, {
      method: "POST",
      headers: {
        "X-Admin-Key": key,
        "X-Presence-Client-Ip": clientAddressOf(request.headers),
      },
      cache: "no-store",
    });
  } catch {
    return Response.json({ error: "Backend unreachable" }, { status: 502 });
  }

  if (response.status === 429) {
    return Response.json(
      { error: "Too many failed attempts, try again in a minute" },
      { status: 429 },
    );
  }
  const token = response.ok ? tokenOf(await response.json()) : null;
  if (token === null) {
    return Response.json({ error: "Invalid admin key" }, { status: 401 });
  }

  const cookieOptions = sessionCookieOptions(request.headers.get("x-forwarded-proto"));
  const reply = NextResponse.json({ ok: true });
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
    const response = await fetch(`${BACKEND_URL}/api/setup`, {
      headers: { "X-Session-Token": token },
      cache: "no-store",
    });
    const body: unknown = response.ok ? await response.json() : null;
    return isRecord(body) && isString(body["completedAt"]);
  } catch {
    return false;
  }
}
