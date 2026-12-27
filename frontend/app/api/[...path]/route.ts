import { type NextRequest } from "next/server";

import { bearerTokenOf, guardHeadersOf, isRequestAllowed } from "@/lib/request-guard";
import { clientAddressOf, SESSION_COOKIE } from "@/lib/session";
import { isTokenRoute } from "@/lib/token-routes";

// Resolved at request time so the container's BACKEND_URL is honored
// (rewrites in next.config are baked at build time in standalone output).
const BACKEND_URL = process.env["BACKEND_URL"] ?? "http://localhost:1011";

async function proxy(
  request: NextRequest,
  { params }: { params: Promise<{ path: string[] }> },
): Promise<Response> {
  if (!isRequestAllowed(request.method, guardHeadersOf(request.headers))) {
    return Response.json({ error: "Forbidden origin" }, { status: 403 });
  }

  const { path } = await params;
  // These answer a session token: only /auth/login and /auth/bootstrap may call them, to keep it in the HttpOnly cookie.
  if (request.method === "POST" && isTokenRoute(path)) {
    return Response.json({ error: "Not found" }, { status: 404 });
  }
  // Re-encoded: a decoded ?, # or / would otherwise end or split the path the block judged.
  const target = `${BACKEND_URL}/api/${path.map(encodeURIComponent).join("/")}${request.nextUrl.search}`;

  const contentType = request.headers.get("content-type");

  // Only Content-Type and one credential go through: the backend refuses writes
  // carrying the browser's Origin / Sec-Fetch-Site, and trusts X-Presence-Client-Ip,
  // so no incoming header is ever forwarded as is. The client address comes from
  // the socket (see socket-address.ts), so the backend throttles each client apart.
  const headers: Record<string, string> = {
    "X-Presence-Client-Ip": clientAddressOf(request.headers),
  };
  if (contentType) {
    headers["Content-Type"] = contentType;
  }
  // A bearer token wins and the cookie stays behind: the backend refuses both at once.
  const apiToken = bearerTokenOf(request.headers);
  const sessionToken = request.cookies.get(SESSION_COOKIE)?.value;
  if (apiToken !== null) {
    headers["X-Api-Token"] = apiToken;
  } else if (sessionToken) {
    headers["X-Session-Token"] = sessionToken;
  }

  // Streamed, never buffered here: the backend's body limits apply (a backup restore
  // uploads a zip) and a huge upload cannot exhaust this process's memory.
  // Node's fetch needs duplex for a stream body; the DOM RequestInit type lacks it.
  const init: RequestInit & { duplex: "half" } = {
    method: request.method,
    headers,
    body: request.body,
    duplex: "half",
    cache: "no-store",
  };

  try {
    const response = await fetch(target, init);

    if (response.status === 204 || response.status === 304) {
      return new Response(null, { status: response.status });
    }

    const responseHeaders: Record<string, string> = {
      "Content-Type": response.headers.get("content-type") ?? "application/json",
    };
    const cacheControl = response.headers.get("cache-control");
    if (cacheControl) {
      responseHeaders["Cache-Control"] = cacheControl;
    }
    // Keeps the backup's file name on the download.
    const disposition = response.headers.get("content-disposition");
    if (disposition) {
      responseHeaders["Content-Disposition"] = disposition;
    }

    // Stream the body through (required for the SSE status stream).
    return new Response(response.body, {
      status: response.status,
      headers: responseHeaders,
    });
  } catch {
    return Response.json({ error: "Backend unreachable" }, { status: 502 });
  }
}

export { proxy as GET, proxy as POST, proxy as PUT, proxy as DELETE };
