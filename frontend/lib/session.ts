/** Holds the backend's session token, never the admin key itself. */
export const SESSION_COOKIE = "presence_session";

const SESSION_MAX_AGE_SECONDS = 60 * 60 * 24 * 30;
const MAX_ADDRESS_LENGTH = 64;

/**
 * The client address the backend rate-limits failed logins on: the last
 * X-Forwarded-For entry, the one Pangolin's Traefik appends. Traefik is the only
 * way in (the container publishes no port) and drops any X-Forwarded-For the
 * client sent, so the client cannot pick this value.
 */
export function clientAddressOf(headers: Headers): string {
  const last = headers.get("x-forwarded-for")?.split(",").at(-1)?.trim() ?? "";
  return last.slice(0, MAX_ADDRESS_LENGTH) || "unknown";
}

export interface SessionCookieOptions {
  httpOnly: boolean;
  sameSite: "strict";
  secure: boolean;
  path: string;
  maxAge: number;
}

/** `secure` only when the client reached us over HTTPS: TLS ends at the reverse proxy, which says so in X-Forwarded-Proto. */
export function sessionCookieOptions(forwardedProto: string | null): SessionCookieOptions {
  const firstHop = forwardedProto?.split(",")[0]?.trim().toLowerCase();
  return {
    httpOnly: true,
    sameSite: "strict",
    secure: firstHop === "https",
    path: "/",
    maxAge: SESSION_MAX_AGE_SECONDS,
  };
}
