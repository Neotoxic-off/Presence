/** Backend routes that answer a session token: only the /auth route handlers may call them. */
const TOKEN_ROUTES = new Set(["auth/login", "users/bootstrap"]);

/** Decodes until stable: a %25 hides one more layer each time. */
function decoded(segment: string): string {
  let current = segment;
  for (let pass = 0; pass < 5; pass++) {
    let next: string;
    try {
      next = decodeURIComponent(current);
    } catch {
      return current;
    }
    if (next === current) {
      return current;
    }
    current = next;
  }
  return current;
}

/**
 * The path as the backend would route it: ASP.NET ignores case and empty
 * segments, fetch resolves dot segments before sending, and the path ends at
 * the first ? or #.
 */
export function routeOf(path: readonly string[]): string {
  const [pathPart = ""] = decoded(path.join("/")).split(/[?#]/);
  const segments: string[] = [];
  for (const segment of pathPart.toLowerCase().split(/[/\\]/)) {
    if (segment === "..") {
      segments.pop();
    } else if (segment !== "" && segment !== ".") {
      segments.push(segment);
    }
  }
  return segments.join("/");
}

export function isTokenRoute(path: readonly string[]): boolean {
  return TOKEN_ROUTES.has(routeOf(path));
}
