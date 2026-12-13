import type { Account, AccountStatus } from "@/lib/api";
import { formatHours } from "@/lib/format";
import { formatPlayers } from "@/lib/steam-progress";

const LIVE_STATUSES: readonly AccountStatus[] = [
  "InGame",
  "Paused",
  "PlayingElsewhere",
  "InUseElsewhere",
];

/** True while the account holds a logged-on Steam session, whatever it plays. */
export function isLive(status: AccountStatus): boolean {
  return LIVE_STATUSES.includes(status);
}

/** The backend buckets playtime per UTC day, keyed "yyyy-MM-dd". */
function utcDay(now: Date): string {
  return now.toISOString().slice(0, 10);
}

/** Minutes emulated today; 0 when the history has no entry for today. */
export function todayMinutes(account: Pick<Account, "daily">, now: Date): number {
  return account.daily.find((day) => day.date === utcDay(now))?.minutes ?? 0;
}

/** Share of the account's hour goal reached, 0-100; null when no goal is set. */
export function goalPercent(
  account: Pick<Account, "goalHours" | "emulatedMinutes">,
): number | null {
  if (account.goalHours <= 0) {
    return null;
  }
  return Math.min(100, (account.emulatedMinutes / (account.goalHours * 60)) * 100);
}

/** Card drops still to farm across the account's games; null until the badges are read. */
export function dropsLeft(account: Pick<Account, "cardDrops">): number | null {
  return account.cardDrops?.reduce((sum, game) => sum + game.dropsRemaining, 0) ?? null;
}

/**
 * The one info line under every Now Playing tile: emulated hours, then
 * achievements and how many people play the game right now, when known.
 */
export function tileFacts(
  account: Pick<Account, "emulatedMinutes" | "achievements">,
  players: number | undefined,
): string[] {
  const facts = [`${formatHours(account.emulatedMinutes)} emulated`];
  if (account.achievements) {
    facts.push(`${account.achievements.unlocked} / ${account.achievements.total} achievements`);
  }
  if (players !== undefined) {
    facts.push(formatPlayers(players));
  }
  return facts;
}
