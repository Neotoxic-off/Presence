import { type NextRequest } from "next/server";

import { isRequestAllowed, parseAllowedHosts } from "@/lib/request-guard";

// Resolved at request time so the container's BACKEND_URL is honored
// (rewrites in next.config are baked at build time in standalone output).
const BACKEND_URL = process.env.BACKEND_URL ?? "http://localhost:1011";
const ALLOWED_HOSTS = parseAllowedHosts(process.env.ALLOWED_HOSTS);

async function proxy(
  request: NextRequest,
  { params }: { params: Promise<{ path: string[] }> },
): Promise<Response> {
  const guardHeaders = {
    host: request.headers.get("host"),
    origin: request.headers.get("origin"),
    referer: request.headers.get("referer"),
  };
  if (!isRequestAllowed(request.method, guardHeaders, ALLOWED_HOSTS)) {
    return Response.json({ error: "Forbidden host or origin" }, { status: 403 });
  }

  const { path } = await params;
  const target = `${BACKEND_URL}/api/${path.join("/")}${request.nextUrl.search}`;

  const contentType = request.headers.get("content-type");
  const hasBody = request.method !== "GET" && request.method !== "HEAD";

  // Only Content-Type goes through: the backend refuses writes carrying the
  // browser's Origin / Sec-Fetch-Site, so those must never be forwarded.
  const headers: Record<string, string> = {};
  if (contentType) {
    headers["Content-Type"] = contentType;
  }

  try {
    const response = await fetch(target, {
      method: request.method,
      headers,
      // Buffered as bytes, not text: backup restore uploads a zip.
      body: hasBody ? await request.arrayBuffer() : undefined,
      cache: "no-store",
    });

    if (response.status === 204 || response.status === 304) {
      return new Response(null, { status: response.status });
    }

    const responseHeaders: Record<string, string> = {
      "Content-Type":
        response.headers.get("content-type") ?? "application/json",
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
