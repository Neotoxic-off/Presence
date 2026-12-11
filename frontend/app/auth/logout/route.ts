import { type NextRequest, NextResponse } from "next/server";

import { guardHeadersOf, isRequestAllowed } from "@/lib/request-guard";
import { SESSION_COOKIE } from "@/lib/session";

const BACKEND_URL = process.env["BACKEND_URL"] ?? "http://localhost:1011";

async function revokeSession(token: string): Promise<NextResponse> {
  try {
    await fetch(`${BACKEND_URL}/api/auth/logout`, {
      method: "POST",
      headers: { "X-Session-Token": token },
      cache: "no-store",
    });
  } catch {
    return NextResponse.json(
      { error: "Backend unreachable: the session stays valid on the server" },
      { status: 502 },
    );
  }
  return NextResponse.json({ ok: true });
}

export async function POST(request: NextRequest): Promise<NextResponse> {
  if (!isRequestAllowed(request.method, guardHeadersOf(request.headers))) {
    return NextResponse.json({ error: "Forbidden origin" }, { status: 403 });
  }

  const token = request.cookies.get(SESSION_COOKIE)?.value;
  const reply = token ? await revokeSession(token) : NextResponse.json({ ok: true });
  // The cookie goes either way; a 401 from the backend means the session was already dead.
  reply.cookies.delete(SESSION_COOKIE);
  return reply;
}
