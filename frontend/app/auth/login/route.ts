import { type NextRequest } from "next/server";

import { guardHeadersOf, isRequestAllowed } from "@/lib/request-guard";
import { BODY_TOO_LARGE, bodyTooLarge, fieldsOf, signInThrough } from "@/lib/sign-in";
import { MAX_PASSWORD_LENGTH } from "@/lib/users";

// Loose on purpose: the backend judges the name, and a wrong one gets the same answer as a wrong password.
const BOUNDS = { username: [1, 64], password: [1, MAX_PASSWORD_LENGTH] } as const;

export async function POST(request: NextRequest): Promise<Response> {
  if (!isRequestAllowed(request.method, guardHeadersOf(request.headers))) {
    return Response.json({ error: "Forbidden origin" }, { status: 403 });
  }

  const credentials = await fieldsOf(request, BOUNDS);
  if (credentials === BODY_TOO_LARGE) {
    return bodyTooLarge();
  }
  if (credentials === null) {
    return Response.json({ error: "Enter your username and password" }, { status: 400 });
  }
  return signInThrough(request, "/api/auth/login", credentials);
}
