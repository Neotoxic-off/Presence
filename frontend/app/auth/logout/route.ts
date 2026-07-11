import { cookies } from "next/headers";

export async function POST(): Promise<Response> {
  (await cookies()).delete("presence_admin_key");
  return Response.json({ ok: true });
}
