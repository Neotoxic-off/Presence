// Guards the API proxy now that the app has no login of its own:
// the Host check stops DNS rebinding, the Origin/Referer check stops CSRF.
// Ports are ignored: the attacker controls the hostname, not the port, and the
// same app is reached on :1010 locally and on :443 through Pangolin.

const DEFAULT_ALLOWED_HOSTS = ["localhost", "127.0.0.1"];
const MUTATING_METHODS = new Set(["POST", "PUT", "PATCH", "DELETE"]);

export interface GuardHeaders {
  host: string | null;
  origin: string | null;
  referer: string | null;
}

function hostnameOf(url: string): string | null {
  return URL.canParse(url) ? new URL(url).hostname : null;
}

function hostnameOfHostHeader(host: string): string | null {
  return hostnameOf(`http://${host}`);
}

/** Parses the comma-separated ALLOWED_HOSTS value; empty or unset means localhost only. */
export function parseAllowedHosts(value: string | undefined): Set<string> {
  const hosts = (value ?? "")
    .split(",")
    .map((entry) => hostnameOfHostHeader(entry.trim()))
    .filter((host): host is string => host !== null && host !== "");
  return new Set(hosts.length > 0 ? hosts : DEFAULT_ALLOWED_HOSTS);
}

export function isRequestAllowed(
  method: string,
  headers: GuardHeaders,
  allowedHosts: ReadonlySet<string>,
): boolean {
  const host = headers.host === null ? null : hostnameOfHostHeader(headers.host);
  if (host === null || !allowedHosts.has(host)) {
    return false;
  }
  if (!MUTATING_METHODS.has(method.toUpperCase())) {
    return true;
  }
  const source = headers.origin ?? headers.referer;
  const sourceHost = source === null ? null : hostnameOf(source);
  return sourceHost !== null && allowedHosts.has(sourceHost);
}
