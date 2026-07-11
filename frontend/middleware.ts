import { NextResponse, type NextRequest } from "next/server";

const COOKIE_NAME = "presence_admin_key";

export function middleware(request: NextRequest) {
  const hasKey = request.cookies.has(COOKIE_NAME);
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
