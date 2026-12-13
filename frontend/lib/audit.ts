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

/** "Admin-1 (Admin, token)": who, with the role and the credential they used then. */
export function actorLabel(entry: AuditEntry): string {
  const via = entry.via.startsWith("token:") ? "token" : entry.via;
  const details = [entry.role, via].filter((part) => part !== "");
  return details.length > 0 ? `${entry.username} (${details.join(", ")})` : entry.username;
}

/** "POST /accounts/{username}/stop", with the id the route acted on when it has one. */
export function actionLabel(entry: AuditEntry): string {
  const route = entry.route.replace(/^\/api/, "").replace(/\/$/, "");
  const action = `${entry.method} ${route === "" ? "/" : route}`;
  return entry.target === null ? action : `${action} · ${entry.target}`;
}

/** "OK 200" for a 2xx or 3xx, "Failed 401" otherwise. */
export function resultLabel(status: number): string {
  return `${status < 400 ? "OK" : "Failed"} ${String(status)}`;
}

/** Whether a page after `page` exists. */
export function hasNextPage(page: AuditPage): boolean {
  return page.page * page.pageSize < page.total;
}
