import { type NextRequest } from "next/server";

import { guardHeadersOf, isRequestAllowed } from "@/lib/request-guard";
import { BODY_TOO_LARGE, bodyTooLarge, fieldsOf, signInThrough } from "@/lib/sign-in";
import { MAX_PASSWORD_LENGTH } from "@/lib/users";

const BOUNDS = { code: [1, 64], username: [1, 64], password: [1, MAX_PASSWORD_LENGTH] } as const;

/** Creates the first admin with the setup code from the logs, then signs them in. */
export async function POST(request: NextRequest): Promise<Response> {
  if (!isRequestAllowed(request.method, guardHeadersOf(request.headers))) {
    return Response.json({ error: "Forbidden origin" }, { status: 403 });
  }

  const fields = await fieldsOf(request, BOUNDS);
  if (fields === BODY_TOO_LARGE) {
    return bodyTooLarge();
  }
  if (fields === null) {
    return Response.json(
      { error: "Enter the setup code, a username and a password" },
      { status: 400 },
    );
  }
  return signInThrough(request, "/api/users/bootstrap", fields);
}
