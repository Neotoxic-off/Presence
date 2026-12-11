import { NextResponse, type NextRequest } from "next/server";

import { SESSION_COOKIE } from "@/lib/session";

export function proxy(request: NextRequest): NextResponse {
  const hasKey = request.cookies.has(SESSION_COOKIE);
  const isLogin = request.nextUrl.pathname === "/login";

  if (!hasKey && !isLogin) {
    return NextResponse.redirect(new URL("/login", request.url));
  }
  if (hasKey && isLogin) {
    return NextResponse.redirect(new URL("/", request.url));
  }
  return NextResponse.next();
}

export const config = {
  // Pages only: API proxy and auth routes must answer JSON, not redirect.
  matcher: ["/((?!_next|api|auth|favicon.ico).*)"],
};
