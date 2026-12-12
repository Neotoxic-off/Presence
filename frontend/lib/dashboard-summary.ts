import type { Account, AccountStatus } from "@/lib/api";

/** True when the account needs a human: dead token, no way to log on, or Family View locking it. */
export function needsAttention(
  account: Pick<Account, "status" | "tokenState" | "health">,
): boolean {
  return (
    account.status === "Error" || account.tokenState !== "ok" || account.health?.familyView === true
  );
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
