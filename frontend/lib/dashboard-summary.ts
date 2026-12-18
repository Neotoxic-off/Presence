import type { Account, AccountHealth, AccountStatus } from "@/lib/api";

/** What the "needs you" rule reads; the Fleet metrics carry no Family View. */
export type AttentionFields = Pick<Account, "status" | "tokenState"> & {
  health?: Pick<AccountHealth, "familyView"> | null;
};

/**
 * True when the account needs a human: dead or dying token, a worker in error,
 * or Family View locking it. A stopped, paused or reconnecting account does not:
 * Presence retries on its own. Home and Fleet both count with this rule.
 */
export function needsAttention(account: AttentionFields): boolean {
  return (
    account.status === "Error" || account.tokenState !== "ok" || account.health?.familyView === true
  );
}

/** The button an attention row offers: re-link a bad token, start a worker left in error, else open Health. */
export type AttentionFix = "relink" | "restart" | "health";

export function attentionFix(account: AttentionFields): AttentionFix {
  if (account.tokenState !== "ok") return "relink";
  if (account.status === "Error") return "restart";
  return "health";
}

/** The headline's call to action, e.g. "1 needs you", "3 need you". */
export function needYouLabel(count: number): string {
  return count === 1 ? "1 needs you" : `${count} need you`;
}

/* A fixed order, so the same statuses always read the same sentence whatever the list order. */
const SUMMARY_ORDER: readonly (readonly [AccountStatus, string])[] = [
  ["InGame", "in-game"],
  ["Connecting", "connecting"],
  ["Authenticating", "authenticating"],
  ["PlayingElsewhere", "playing elsewhere"],
  ["InUseElsewhere", "in use elsewhere"],
  ["Paused", "paused"],
  ["Error", "in error"],
  ["Stopped", "stopped"],
];

/**
 * How many accounts sit in each state, e.g. "2 in-game, 1 stopped": the text of
 * a polite live region, which speaks only when this sentence changes.
 */
export function statusSummary(statuses: readonly AccountStatus[]): string {
  return SUMMARY_ORDER.map(([status, label]) => ({
    label,
    count: statuses.filter((candidate) => candidate === status).length,
  }))
    .filter(({ count }) => count > 0)
    .map(({ label, count }) => `${count} ${label}`)
    .join(", ");
}
