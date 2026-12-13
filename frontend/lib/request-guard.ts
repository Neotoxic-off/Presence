// CSRF guard for the state-changing routes (API proxy, login, logout): a write
// must come from a page of this same origin, compared as host:port with the
// request's Host. Needs no config. DNS rebinding is covered by the login: the
// attacker's origin never holds the session cookie.

const MUTATING_METHODS = new Set(["POST", "PUT", "PATCH", "DELETE"]);
const BEARER = /^Bearer\s+(\S+)$/i;

export interface GuardHeaders {
  host: string | null;
  origin: string | null;
  referer: string | null;
  /** An `Authorization: Bearer …` header: a script, or a page that passed a CORS preflight. */
  bearer: boolean;
}

/** The credential of an `Authorization: Bearer …` header, or null. */
export function bearerTokenOf(headers: Headers): string | null {
  return BEARER.exec(headers.get("authorization") ?? "")?.[1] ?? null;
}

export function guardHeadersOf(headers: Headers): GuardHeaders {
  return {
    host: headers.get("host"),
    origin: headers.get("origin"),
    referer: headers.get("referer"),
    bearer: bearerTokenOf(headers) !== null,
  };
}

/** host[:port] of a URL, lowercased, default port dropped; null when unparsable (e.g. the opaque "null" origin). */
function hostOf(url: string): string | null {
  return URL.canParse(url) ? new URL(url).host : null;
}

export function isRequestAllowed(method: string, headers: GuardHeaders): boolean {
  if (!MUTATING_METHODS.has(method.toUpperCase())) {
    return true;
  }
  // A cross-origin page cannot set Authorization without a preflight, which nothing here answers.
  if (headers.bearer && headers.origin === null) {
    return true;
  }
  const source = headers.origin ?? headers.referer;
  if (source === null || headers.host === null) {
    return false;
  }
  const sourceHost = hostOf(source);
  return sourceHost !== null && sourceHost === hostOf(`http://${headers.host}`);
}
