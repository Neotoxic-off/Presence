"use client";

import { useEffect, useState } from "react";
import { RefreshCw } from "lucide-react";

import {
  claimFreeGamesOnAllAccounts,
  listFreeGames,
  refreshFreeGames,
  setFreeGamesAutoClaim,
  type Account,
  type FreeGame,
} from "@/lib/api";
import {
  claimableCount,
  claimSummary,
  freeGameKind,
  freeGameStatus,
  type FreeGameKind,
  type FreeGameStatus,
} from "@/lib/free-games";
import { toast } from "@/lib/toast";
import { GameCapsule } from "@/components/game-capsule";
import { GameTile, Shelf, TileBadge } from "@/components/game-tile";
import { ShelfCarousel } from "@/components/shelf-carousel";
import { Button } from "@/components/ui/button";

/** Each kind's corner pill: its words, tone and how it is claimed. */
const KIND_BADGES: Record<
  FreeGameKind,
  { label: string; tone: "lavender" | "mint" | "peach"; hint: string }
> = {
  "free-to-play": {
    label: "Free-to-play",
    tone: "lavender",
    hint: "Free-to-play: claimed from here over the Steam session",
  },
  giveaway: {
    label: "Giveaway",
    tone: "mint",
    hint: "Free to keep for a while: claimed through the store with its free package",
  },
  "store-only": {
    label: "Store page only",
    tone: "peach",
    hint: "Store-side giveaway with no free package listed — take it from the store page",
  },
};

/** Shown instead of the kind once every account owns the game: nothing left to claim. */
const IN_LIBRARY_BADGE = {
  label: "In library",
  tone: "live",
  hint: "Already in every account's library",
} as const;

/** Shown instead of the kind when the accounts still lacking the DLC lack its base game too: Steam would refuse it. */
function needsBaseBadge(game: FreeGame): { label: string; tone: "peach"; hint: string } {
  const base = game.baseName ?? `app ${String(game.baseAppId)}`;
  return {
    label: `Needs ${base}`,
    tone: "peach",
    hint: `DLC: Steam only adds it to an account that owns ${base}`,
  };
}

function FreeGameTile({
  game,
  index,
  status,
}: {
  game: FreeGame;
  index: number;
  status: FreeGameStatus;
}): React.JSX.Element {
  const kind =
    status === "in-library"
      ? IN_LIBRARY_BADGE
      : status === "needs-base"
        ? needsBaseBadge(game)
        : KIND_BADGES[freeGameKind(game)];
  return (
    <GameTile
      size="small"
      index={index}
      href={`https://store.steampowered.com/app/${game.appId}`}
      external
      art={<GameCapsule appId={game.appId} variant="hero" />}
      badge={
        <TileBadge tone={kind.tone} title={kind.hint}>
          {kind.label}
        </TileBadge>
      }
      name={game.name}
    />
  );
}

function errorText(err: unknown, fallback: string): string {
  return err instanceof Error ? err.message : fallback;
}

/**
 * Games that cost nothing right now, found by the backend's store sweep, with
 * a one-click claim on every account, running or stopped. Free-to-play licences come over the
 * client session, free-to-keep promotions through the store with their free
 * package; a promotion without one has to be taken from the store page.
 */
export function FreeGamesCard({ accounts }: { accounts: Account[] }): React.JSX.Element | null {
  const [games, setGames] = useState<FreeGame[] | null>(null);
  const [autoClaim, setAutoClaim] = useState(false);
  // Account username → listed games (and DLC base games) already in its
  // library (a stopped one from its last read); one never read is missing.
  const [owned, setOwned] = useState<Partial<Record<string, number[]>>>({});
  const [busy, setBusy] = useState<"claim" | "refresh" | null>(null);

  useEffect(() => {
    listFreeGames().then(
      (response) => {
        setGames(response.games);
        setAutoClaim(response.autoClaim);
        setOwned(response.owned ?? {});
      },
      () => {
        setGames([]);
      },
    );
  }, []);

  async function claimAll(): Promise<void> {
    setBusy("claim");
    try {
      // Every account in turn, a stopped one through a short claim-only logon; each skips what it owns or cannot take.
      const result = await claimFreeGamesOnAllAccounts();
      toast(claimSummary(result), {
        label: "Details",
        run: () => {
          for (const account of result.accounts) {
            toast(`${account.username}: ${account.result.message}`);
          }
        },
      });
      // Only games seen in the library count: they stop being offered at once.
      // An unread library stays unknown, or every DLC would read as missing its base.
      setOwned((current) => {
        const next = { ...current };
        for (const { username, result: claimed } of result.accounts) {
          const known = current[username];
          if (known !== undefined) {
            next[username] = [...known, ...claimed.granted, ...(claimed.alreadyOwned ?? [])];
          }
        }
        return next;
      });
    } catch (err) {
      toast(`Claim failed: ${errorText(err, "request failed")}`);
    } finally {
      setBusy(null);
    }
  }

  async function refresh(): Promise<void> {
    setBusy("refresh");
    try {
      const response = await refreshFreeGames();
      setGames(response.games);
      setOwned(response.owned ?? {});
    } catch (err) {
      toast(`Store sweep failed: ${errorText(err, "request failed")}`);
    } finally {
      setBusy(null);
    }
  }

  async function toggleAutoClaim(enabled: boolean): Promise<void> {
    setAutoClaim(enabled);
    try {
      const response = await setFreeGamesAutoClaim(enabled);
      setAutoClaim(response.autoClaim);
    } catch (err) {
      setAutoClaim(!enabled);
      toast(errorText(err, "Could not save the setting"));
    }
  }

  // Shown even with an empty list, so the auto-claim toggle stays reachable
  // between giveaways; only the very first load hides the card.
  if (games === null) {
    return null;
  }

  // One library per account; undefined when never read (ownership unknown, so claimable).
  const libraries = accounts.map((account) => owned[account.username]);
  const claimable = claimableCount(games, libraries);
  const anyClaimable = games.some((game) => freeGameKind(game) !== "store-only");

  return (
    <Shelf
      id="free-games-heading"
      title={
        <>
          Free right now
          <span className="font-normal text-muted-foreground tabular-nums">{games.length}</span>
        </>
      }
      actions={
        <div className="flex flex-wrap items-center gap-2">
          {accounts.length > 0 &&
            anyClaimable &&
            (claimable > 0 ? (
              /* The dashboard's one primary action: there is something to claim. */
              <Button
                size="sm"
                variant="primary"
                pending={busy === "claim"}
                disabled={busy !== null}
                onClick={() => void claimAll()}
              >
                Claim all ({claimable} on {accounts.length} account
                {accounts.length === 1 ? "" : "s"})
              </Button>
            ) : (
              <span className="text-[13px] text-muted-foreground">Nothing to claim</span>
            ))}
          <Button
            size="icon"
            variant="outline"
            aria-label="Sweep the store now"
            title="Sweep the store now (takes about a minute)"
            pending={busy === "refresh"}
            disabled={busy !== null}
            onClick={() => void refresh()}
          >
            {busy !== "refresh" && <RefreshCw />}
          </Button>
        </div>
      }
    >
      {games.length === 0 ? (
        <p className="rounded-lg border border-border bg-card px-3 py-2.5 text-[13px] text-muted-foreground">
          Nothing free at the moment. The store is swept a few times a day.
        </p>
      ) : (
        <ShelfCarousel label="Free games">
          {games.map((game, index) => (
            <li key={game.appId}>
              <FreeGameTile game={game} index={index} status={freeGameStatus(game, libraries)} />
            </li>
          ))}
        </ShelfCarousel>
      )}

      <label className="flex items-start gap-2 text-[13px] text-muted-foreground">
        <input
          type="checkbox"
          checked={autoClaim}
          onChange={(event) => void toggleAutoClaim(event.target.checked)}
          className="mt-0.5 size-4 shrink-0 accent-[var(--foreground)]"
        />
        Auto-add free games and DLC to every account (a stopped one logs on briefly when a new game
        shows up), and every hour the free DLC of the games each running account owns
      </label>
    </Shelf>
  );
}
