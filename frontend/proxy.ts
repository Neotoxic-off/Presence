import { NextResponse, type NextRequest } from "next/server";

import { SESSION_COOKIE } from "@/lib/session";
import { SETUP_COOKIE, SETUP_DONE } from "@/lib/setup";

const SETUP_PATH = "/setup";

function redirect(request: NextRequest, path: string): NextResponse {
  return NextResponse.redirect(new URL(path, request.url));
}

export function proxy(request: NextRequest): NextResponse {
  const path = request.nextUrl.pathname;
  const hasKey = request.cookies.has(SESSION_COOKIE);
  const isLogin = path === "/login";
  const isSetup = path === SETUP_PATH;

  // The wizard opens without a session: its first step creates the first admin (it sends to /login once one exists).
  if (!hasKey) {
    return isLogin || isSetup ? NextResponse.next() : redirect(request, "/login");
  }
  if (isLogin) {
    return redirect(request, "/");
  }

  // Optimistic, from the cookie only: the setup page reads the real state from the backend.
  const setupDone = request.cookies.get(SETUP_COOKIE)?.value === SETUP_DONE;
  if (!setupDone && !isSetup) {
    return redirect(request, SETUP_PATH);
  }
  if (setupDone && isSetup) {
    return redirect(request, "/");
  }
  return NextResponse.next();
}

export const config = {
  // Pages only: API proxy and auth routes must answer JSON, not redirect.
  // The app icon doubles as the brand mark on the login page. The browser fetches
  // the manifest, its icons and the service worker without the session cookie.
  matcher: [
    "/((?!_next|api|auth|favicon.ico|icon.png|apple-icon.png|icon-192.png|icon-512.png|icon-maskable.png|manifest.webmanifest|sw.js).*)",
  ],
};
