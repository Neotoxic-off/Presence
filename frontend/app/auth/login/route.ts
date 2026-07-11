import { cookies } from "next/headers";

const BACKEND_URL = process.env.BACKEND_URL ?? "http://localhost:1011";
const COOKIE_NAME = "presence_admin_key";
const COOKIE_MAX_AGE_SECONDS = 60 * 60 * 24 * 30;

export async function POST(request: Request): Promise<Response> {
  let key: unknown;
  try {
    ({ key } = (await request.json()) as { key?: unknown });
  } catch {
    // fall through to validation below
  }

  if (typeof key !== "string" || key.length === 0) {
    return Response.json({ error: "Admin key is required" }, { status: 400 });
  }

  try {
    const response = await fetch(`${BACKEND_URL}/api/auth/check`, {
      headers: { "X-Admin-Key": key },
      cache: "no-store",
    });

    if (!response.ok) {
      return Response.json({ error: "Invalid admin key" }, { status: 401 });
    }
  } catch {
    return Response.json({ error: "Backend unreachable" }, { status: 502 });
  }

  (await cookies()).set(COOKIE_NAME, key, {
    httpOnly: true,
    sameSite: "lax",
    path: "/",
    maxAge: COOKIE_MAX_AGE_SECONDS,
  });

  return Response.json({ ok: true });
}
