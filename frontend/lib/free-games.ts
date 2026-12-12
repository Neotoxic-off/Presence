import type { ClaimAllResult, FreeGame } from "@/lib/api";

/**
 * How a free game reaches an account: free-to-play licences come over the
 * client session, giveaways through the store with their free package; a
 * giveaway without one has to be taken from the store page by hand.
 */
export type FreeGameKind = "free-to-play" | "giveaway" | "store-only";

export function freeGameKind(game: Pick<FreeGame, "permanentlyFree" | "packageId">): FreeGameKind {
  if (game.permanentlyFree) {
    return "free-to-play";
  }
  return game.packageId ? "giveaway" : "store-only";
}

/** One running account's library; `undefined` when it could not be read (unknown, not empty). */
export type Library = readonly number[] | undefined;

type ClaimInput = Pick<FreeGame, "appId" | "permanentlyFree" | "packageId" | "baseAppId">;

/** A DLC whose base game is not in `library`: Steam refuses to add it. */
export function needsBaseGame(game: Pick<FreeGame, "baseAppId">, library: Library): boolean {
  return library !== undefined && game.baseAppId != null && !library.includes(game.baseAppId);
}

/** Whether an account with `library` can still take `game` from here. */
function claimableOn(game: ClaimInput, library: Library): boolean {
  return (
    freeGameKind(game) !== "store-only" &&
    !library?.includes(game.appId) &&
    !needsBaseGame(game, library)
  );
}

/**
 * Games "Claim all" can add: those at least one running account (`libraries`,
 * one per account) can still take — no store-only giveaway, nothing already
 * owned, no DLC without its base game.
 */
export function claimableCount(
  games: readonly ClaimInput[],
  libraries: readonly Library[],
): number {
  return games.filter((game) => libraries.some((library) => claimableOn(game, library))).length;
}

/**
 * A game's tile across the running accounts: `in-library` once every one owns
 * it, `needs-base` when none that lacks it can take it for want of the base
 * game, `open` otherwise (its kind tells how it is claimed).
 */
export type FreeGameStatus = "open" | "in-library" | "needs-base";

export function freeGameStatus(game: ClaimInput, libraries: readonly Library[]): FreeGameStatus {
  if (libraries.length === 0) {
    return "open";
  }
  if (libraries.every((library) => library?.includes(game.appId))) {
    return "in-library";
  }
  return freeGameKind(game) !== "store-only" &&
    !libraries.some((library) => claimableOn(game, library))
    ? "needs-base"
    : "open";
}

/** One line for a claim on every account, e.g. "Added 3 game(s) on 2 account(s) · 1 failed". */
export function claimSummary(result: ClaimAllResult): string {
  const added = result.accounts.reduce((sum, account) => sum + account.result.granted.length, 0);
  const accountsAdded = result.accounts.filter((account) => account.result.granted.length > 0);
  const failed = result.accounts.filter((account) => !account.result.ok).length;
  const parts = [
    added > 0
      ? `Added ${String(added)} game(s) on ${String(accountsAdded.length)} account(s)`
      : `Nothing new on ${String(result.accounts.length)} account(s)`,
  ];
  if (failed > 0) {
    parts.push(`${String(failed)} failed`);
  }
  if (result.notRunning.length > 0) {
    parts.push(`${String(result.notRunning.length)} not running`);
  }
  return parts.join(" · ");
}
