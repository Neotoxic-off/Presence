// The Admin's fleet metrics: counts and timings only. Mirrors backend/Api/MetricsReport.cs.

import { ensureOk, readJson, TOKEN_STATES, type TokenState } from "@/lib/api";
import { tokenLabel } from "@/lib/account-row";
import { CONNECTION_STATES, type ConnectionState } from "@/lib/insights-plus";
import {
  arrayOf,
  type Guard,
  isBoolean,
  isNumber,
  isString,
  nullable,
  objectOf,
  oneOf,
} from "@/lib/json-guards";

export interface AccountMetrics {
  username: string;
  status: string;
  connection: ConnectionState;
  tokenState: TokenState;
  /** Unix seconds, null when unknown. */
  tokenExpiresAt: number | null;
  connects: number;
  disconnects: number;
  sessionConflicts: number;
  /** The last 7 days. */
  reconnects: number;
  uptimePercent: number | null;
  lastClaimAt: string | null;
}

export interface WebhookMetrics {
  name: string;
  kind: string;
  enabled: boolean;
  /** Null before the first post. */
  lastOk: boolean | null;
  lastAt: string | null;
}

export interface ProcessMetrics {
  activeSessions: number;
  uptimeSeconds: number;
  memoryBytes: number;
}

export interface FleetReport {
  online: number;
  total: number;
  accounts: AccountMetrics[];
  webhooks: WebhookMetrics[];
  process: ProcessMetrics;
}

const isFleetReport: Guard<FleetReport> = objectOf<FleetReport>({
  online: isNumber,
  total: isNumber,
  accounts: arrayOf(
    objectOf<AccountMetrics>({
      username: isString,
      status: isString,
      connection: oneOf(CONNECTION_STATES),
      tokenState: oneOf(TOKEN_STATES),
      tokenExpiresAt: nullable(isNumber),
      connects: isNumber,
      disconnects: isNumber,
      sessionConflicts: isNumber,
      reconnects: isNumber,
      uptimePercent: nullable(isNumber),
      lastClaimAt: nullable(isString),
    }),
  ),
  webhooks: arrayOf(
    objectOf<WebhookMetrics>({
      name: isString,
      kind: isString,
      enabled: isBoolean,
      lastOk: nullable(isBoolean),
      lastAt: nullable(isString),
    }),
  ),
  process: objectOf<ProcessMetrics>({
    activeSessions: isNumber,
    uptimeSeconds: isNumber,
    memoryBytes: isNumber,
  }),
});

export async function getFleetMetrics(): Promise<FleetReport> {
  const response = await fetch("/api/admin/metrics", { cache: "no-store" });
  return readJson(await ensureOk(response), isFleetReport);
}

export interface FleetAction {
  username: string;
  reason: string;
  /** 0 is the most urgent. */
  rank: number;
}

/** The one thing to fix on the account, worst first; null when it runs fine. */
function actionOf(account: AccountMetrics, nowMs: number): Omit<FleetAction, "username"> | null {
  const token = tokenLabel(account.tokenState, account.tokenExpiresAt, nowMs);
  if (account.tokenState === "expired") return { reason: token, rank: 0 };
  if (account.connection === "Disconnected") return { reason: "Offline", rank: 1 };
  if (account.connection === "BackingOff") return { reason: "Retrying the connection", rank: 2 };
  if (account.tokenState === "expiring") return { reason: token, rank: 3 };
  return null;
}

/** Accounts with a dead or dying refresh token, offline or retrying: most urgent first, then by name. */
export function accountsNeedingAction(
  accounts: readonly AccountMetrics[],
  nowMs: number,
): FleetAction[] {
  return accounts
    .flatMap((account) => {
      const action = actionOf(account, nowMs);
      return action ? [{ username: account.username, ...action }] : [];
    })
    .sort((a, b) => a.rank - b.rank || a.username.localeCompare(b.username));
}

/** The account page, opened on its Health tab. */
export function healthHref(username: string): string {
  return `/accounts/${encodeURIComponent(username)}?tab=health`;
}

/** "All OK", or how many enabled integrations failed their last post; "None" without any enabled. */
export function webhookSummary(webhooks: readonly WebhookMetrics[]): string {
  const enabled = webhooks.filter((webhook) => webhook.enabled);
  const failing = enabled.filter((webhook) => webhook.lastOk === false).length;
  if (enabled.length === 0) return "None";
  return failing === 0 ? "All OK" : `${String(failing)} of ${String(enabled.length)} failing`;
}

export function formatMegabytes(bytes: number): string {
  return `${String(Math.round(bytes / 1_048_576))} MB`;
}

/** Bar width in percent of the largest value; 0 when every value is 0. */
export function barPercent(value: number, max: number): number {
  return max > 0 ? (value / max) * 100 : 0;
}
