// The Admin's fleet metrics: counts and timings only. Mirrors backend/Api/MetricsReport.cs.

import {
  ACCOUNT_STATUSES,
  type AccountStatus,
  ensureOk,
  readJson,
  TOKEN_STATES,
  type TokenState,
} from "@/lib/api";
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
  status: AccountStatus;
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
  /** 7 entries, one per 24 hours, oldest first; null for a day without data. */
  dailyUptime: (number | null)[];
  lastClaimAt: string | null;
}

export interface WebhookMetrics {
  id: string;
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
      status: oneOf(ACCOUNT_STATUSES),
      connection: oneOf(CONNECTION_STATES),
      tokenState: oneOf(TOKEN_STATES),
      tokenExpiresAt: nullable(isNumber),
      connects: isNumber,
      disconnects: isNumber,
      sessionConflicts: isNumber,
      reconnects: isNumber,
      uptimePercent: nullable(isNumber),
      dailyUptime: arrayOf(nullable(isNumber)),
      lastClaimAt: nullable(isString),
    }),
  ),
  webhooks: arrayOf(
    objectOf<WebhookMetrics>({
      id: isString,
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

/** The status colours: mint OK, peach needs action, red failed, muted no data. */
export type Tone = "ok" | "action" | "failed" | "none";

export interface FleetAction {
  username: string;
  reason: string;
  /** 0 is the most urgent. */
  rank: number;
  /** Red when the account is down or cannot log on, peach while it still runs. */
  tone: Tone;
}

/** The one thing to fix on the account, worst first; null when it runs fine. */
function actionOf(account: AccountMetrics, nowMs: number): Omit<FleetAction, "username"> | null {
  const token = tokenLabel(account.tokenState, account.tokenExpiresAt, nowMs);
  if (account.tokenState === "expired") return { reason: token, rank: 0, tone: "failed" };
  if (account.connection === "Disconnected") return { reason: "Offline", rank: 1, tone: "failed" };
  if (account.connection === "BackingOff") {
    return { reason: "Retrying the connection", rank: 2, tone: "action" };
  }
  if (account.tokenState === "expiring") return { reason: token, rank: 3, tone: "action" };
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

const UPTIME_OK = 99;
const UPTIME_ACTION = 90;

/** A day of uptime: mint from 99 %, peach from 90 %, red below, muted without data. */
export function uptimeTone(percent: number | null): Tone {
  if (percent === null) return "none";
  if (percent >= UPTIME_OK) return "ok";
  return percent >= UPTIME_ACTION ? "action" : "failed";
}

/** Enabled integrations whose last post failed, in list order. */
export function failingWebhooks(webhooks: readonly WebhookMetrics[]): WebhookMetrics[] {
  return webhooks.filter((webhook) => webhook.enabled && webhook.lastOk === false);
}

/** "All OK", or how many enabled integrations failed their last post; "None" without any enabled. */
export function webhookSummary(webhooks: readonly WebhookMetrics[]): string {
  const enabled = webhooks.filter((webhook) => webhook.enabled).length;
  const failing = failingWebhooks(webhooks).length;
  if (enabled === 0) return "None";
  return failing === 0 ? "All OK" : `${String(failing)} of ${String(enabled)} failing`;
}

export function formatMegabytes(bytes: number): string {
  return `${String(Math.round(bytes / 1_048_576))} MB`;
}
