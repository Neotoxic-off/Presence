import { cookies } from "next/headers";
import { type NextRequest } from "next/server";

import { guardHeadersOf, isRequestAllowed } from "@/lib/request-guard";
import { SESSION_COOKIE } from "@/lib/session";

const BACKEND_URL = process.env.BACKEND_URL ?? "http://localhost:1011";

export async function POST(request: NextRequest): Promise<Response> {
  if (!isRequestAllowed(request.method, guardHeadersOf(request.headers))) {
    return Response.json({ error: "Forbidden origin" }, { status: 403 });
  }

  const cookieStore = await cookies();
  const token = cookieStore.get(SESSION_COOKIE)?.value;
  // The cookie goes either way; a 401 from the backend means the session was already dead.
  cookieStore.delete(SESSION_COOKIE);

  if (token) {
    try {
      await fetch(`${BACKEND_URL}/api/auth/logout`, {
        method: "POST",
        headers: { "X-Session-Token": token },
        cache: "no-store",
      });
    } catch {
      return Response.json(
        { error: "Backend unreachable: the session stays valid on the server" },
        { status: 502 },
      );
    }
  }
  return Response.json({ ok: true });
}
