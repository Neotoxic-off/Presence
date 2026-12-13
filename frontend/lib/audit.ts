// The audit trail of writes and sign-ins, admin only. Mirrors backend/Api/AuditEndpoints.cs.

import { ensureOk, readJson } from "@/lib/api";
import { arrayOf, isNumber, isString, nullable, objectOf } from "@/lib/json-guards";

export interface AuditEntry {
  /** ISO date. */
  time: string;
  /** "unknown" for a sign-in under a name no user has. */
  userId: string;
  username: string;
  /** The role at that moment; empty when unknown. */
  role: string;
  /** "session", "token:<id>", "password" for a sign-in, empty when anonymous. */
  via: string;
  method: string;
  /** The route pattern, e.g. /api/accounts/{username}/stop. */
  route: string;
  account: string | null;
  target: string | null;
  status: number;
  client: string;
  /** The name of the user, token, integration or account written to; null in entries older than it. */
  targetName: string | null;
}

export interface AuditPage {
  entries: AuditEntry[];
  total: number;
  page: number;
  pageSize: number;
}

export interface AuditFilter {
  user?: string;
  account?: string;
  page?: number;
}

const isAuditPage = objectOf<AuditPage>({
  entries: arrayOf(
    objectOf<AuditEntry>({
      time: isString,
      userId: isString,
      username: isString,
      role: isString,
      via: isString,
      method: isString,
      route: isString,
      account: nullable(isString),
      target: nullable(isString),
      status: isNumber,
      client: isString,
      targetName: nullable(isString),
    }),
  ),
  total: isNumber,
  page: isNumber,
  pageSize: isNumber,
});

/** Newest first; empty filters are left out. */
export async function getAudit(filter: AuditFilter): Promise<AuditPage> {
  const query = new URLSearchParams();
  if (filter.user) query.set("user", filter.user);
  if (filter.account) query.set("account", filter.account);
  if (filter.page !== undefined) query.set("page", String(filter.page));
  const search = query.size > 0 ? `?${query.toString()}` : "";
  const response = await ensureOk(await fetch(`/api/audit${search}`, { cache: "no-store" }));
  return readJson(response, isAuditPage);
}

/** "Admin · via token": the role at that moment and, for a script, its token; empty when anonymous. */
export function actorSuffix(entry: AuditEntry): string {
  const token = entry.via.startsWith("token:") ? "via token" : "";
  return [entry.role, token].filter((part) => part !== "").join(" · ");
}

/** "POST /accounts/{username}/stop": the request as the backend matched it, without /api. */
function requestOf(entry: AuditEntry): string {
  const route = entry.route.replace(/^\/api/, "").replace(/\/$/, "");
  return `${entry.method} ${route === "" ? "/" : route}`;
}

/** The raw request, with the id the route acted on when it has one: the detail behind the sentence. */
export function actionLabel(entry: AuditEntry): string {
  const request = requestOf(entry);
  return entry.target === null ? request : `${request} · ${entry.target}`;
}

/*
 * One sentence per write route of the backend (backend/Api/*Endpoints.cs).
 * {account} is the Steam account in the URL, {user} the Presence user the
 * write named or the one in the URL, {token} and {integration} what it named.
 */
const SENTENCES: Readonly<Record<string, string>> = {
  "PUT /accounts/{username}": "Changed the settings of {account}",
  "DELETE /accounts/{username}": "Removed {account}",
  "POST /accounts/{username}/start": "Started {account}",
  "POST /accounts/{username}/stop": "Stopped {account}",
  "POST /accounts/{username}/pause": "Paused {account}",
  "POST /accounts/{username}/resume": "Resumed {account}",
  "POST /accounts/{username}/pin": "Pinned an achievement on {account}",
  "POST /accounts/{username}/licenses": "Claimed free licenses on {account}",
  "POST /accounts/{username}/keys": "Redeemed keys on {account}",
  "PUT /accounts/{username}/profile/name": "Renamed the Steam profile of {account}",
  "POST /accounts/{username}/security/sessions/{id}/revoke": "Signed {account} out of a device",
  "POST /accounts/{username}/points/claim": "Claimed Points Shop items on {account}",
  "PUT /accounts/{username}/discovery-queue": "Changed the discovery queue of {account}",
  "POST /accounts/{username}/discovery-queue/clear": "Cleared the discovery queue of {account}",
  "POST /accounts/{username}/free-dlc": "Claimed free DLC on {account}",
  "POST /accounts/{username}/claimed-licenses/remove": "Removed claimed licenses from {account}",
  "POST /auth/login": "Signed in",
  "POST /auth/logout": "Signed out",
  "POST /auth/password": "Changed their password",
  "POST /free-games/refresh": "Refreshed the free games",
  "POST /free-games/auto-claim": "Changed the free-game auto-claim",
  "POST /free-games/claim": "Claimed the free games",
  "POST /restore": "Restored a backup",
  "POST /users/bootstrap": "Created the first admin",
  "POST /users": "Created {user}",
  "PUT /users/{id}": "Changed {user}",
  "POST /users/{id}/reset-password": "Reset the password of {user}",
  "DELETE /users/{id}": "Deleted {user}",
  "POST /tokens": "Created {token}",
  "DELETE /tokens/{id}": "Revoked an API token",
  "POST /links": "Started a QR link",
  "DELETE /links/{id}": "Cancelled a QR link",
  "POST /notifications/read": "Marked the notifications read",
  "POST /push/subscriptions": "Added a phone",
  "PUT /push/subscriptions/{id}": "Changed the alerts of a phone",
  "DELETE /push/subscriptions/{id}": "Removed a phone",
  "POST /push/test": "Sent a test push",
  "POST /setup/disclaimer": "Accepted the disclaimer",
  "POST /setup/complete": "Finished the setup",
  "POST /settings/webhooks": "Added {integration}",
  "PUT /settings/webhooks/{id}": "Changed an integration",
  "DELETE /settings/webhooks/{id}": "Deleted an integration",
  "POST /settings/webhooks/{id}/test": "Tested an integration",
};

/**
 * "Started pixelpilgrim", "Created user sam": a sentence for a known route,
 * else the raw request. `userName` turns a user id from the URL into a name
 * when the entry does not name it.
 */
export function describeAction(
  entry: AuditEntry,
  userName: (id: string) => string | undefined,
): string {
  const request = requestOf(entry);
  if (request === "POST /auth/login" && entry.status >= 400) return "Failed to sign in";
  if (request === "POST /links" && entry.targetName !== null) {
    return `Started a QR link for ${entry.targetName}`;
  }
  const sentence = SENTENCES[request];
  if (sentence === undefined) return request;
  const user = entry.targetName ?? (entry.target === null ? undefined : userName(entry.target));
  return sentence
    .replace("{account}", entry.account ?? "an account")
    .replace("{user}", user === undefined ? "a user" : `user ${user}`)
    .replace("{token}", named("API token", entry.targetName))
    .replace("{integration}", named("integration", entry.targetName));
}

/** "API token ci" when the write named it, "an API token" otherwise. */
function named(noun: string, name: string | null): string {
  return name === null ? `an ${noun}` : `${noun} ${name}`;
}

/** "OK" for a 2xx or 3xx, "Failed 401" otherwise: only a failure needs its code. */
export function resultLabel(status: number): string {
  return status < 400 ? "OK" : `Failed ${String(status)}`;
}

/** Whether a page after `page` exists. */
export function hasNextPage(page: AuditPage): boolean {
  return page.page * page.pageSize < page.total;
}
