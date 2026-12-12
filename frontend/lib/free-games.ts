import type { FreeGame } from "@/lib/api";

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

/**
 * Games "Claim all" can add from here: every kind except store-only giveaways,
 * and none already in the account's library (`owned`).
 */
export function claimableCount(
  games: readonly Pick<FreeGame, "appId" | "permanentlyFree" | "packageId">[],
  owned: readonly number[],
): number {
  return games.filter((game) => freeGameKind(game) !== "store-only" && !owned.includes(game.appId))
    .length;
}
