"use client";

import { useEffect, useState } from "react";
import { RefreshCw } from "lucide-react";

import {
  claimFreeGames,
  listFreeGames,
  refreshFreeGames,
  setFreeGamesAutoClaim,
  type Account,
  type FreeGame,
} from "@/lib/api";
import { claimableCount, freeGameKind, type FreeGameKind } from "@/lib/free-games";
import { toast } from "@/lib/toast";
import { GameCapsule } from "@/components/game-capsule";
import { GameTile, Shelf, TileBadge } from "@/components/game-tile";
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

/** Shown instead of the kind once the chosen account owns the game: nothing left to claim. */
const IN_LIBRARY_BADGE = {
  label: "In library",
  tone: "live",
  hint: "Already in this account's library",
} as const;

function FreeGameTile({
  game,
  index,
  owned,
}: {
  game: FreeGame;
  index: number;
  owned: boolean;
}): React.JSX.Element {
  const kind = owned ? IN_LIBRARY_BADGE : KIND_BADGES[freeGameKind(game)];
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
 * a one-click claim on a running account. Free-to-play licences come over the
 * client session, free-to-keep promotions through the store with their free
 * package; a promotion without one has to be taken from the store page.
 */
export function FreeGamesCard({ accounts }: { accounts: Account[] }): React.JSX.Element | null {
  const [games, setGames] = useState<FreeGame[] | null>(null);
  const [autoClaim, setAutoClaim] = useState(false);
  // Running account username → listed games already in its library.
  const [owned, setOwned] = useState<Record<string, number[]>>({});
  const [busy, setBusy] = useState<"claim" | "refresh" | null>(null);
  const [target, setTarget] = useState("");

  const running = accounts.filter(
    (account) => account.status !== "Stopped" && account.status !== "Error",
  );
  // The chosen account may have stopped since: fall back to the first running one.
  const targetAccount =
    running.find((account) => account.username === target) ?? running[0] ?? null;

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

  async function claim(username: string): Promise<void> {
    setBusy("claim");
    try {
      // The backend names the account, what landed, what it already owned and
      // why the rest did not — a count here would imply store-only giveaways
      // reached the account.
      const result = await claimFreeGames(username);
      toast(result.message);
      // Only games seen in the library count: they stop being offered at once.
      setOwned((current) => ({
        ...current,
        [username]: [
          ...(current[username] ?? []),
          ...result.granted,
          ...(result.alreadyOwned ?? []),
        ],
      }));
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

  const targetOwned = targetAccount ? (owned[targetAccount.username] ?? []) : [];
  const claimable = claimableCount(games, targetOwned);
  // The account picker stays while any account could still claim something.
  const anyClaimable = claimableCount(games, []) > 0;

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
          {targetAccount && anyClaimable && (
            <>
              <label className="flex min-w-0 items-center gap-1.5 text-[13px] text-muted-foreground">
                Claim on
                <select
                  value={targetAccount.username}
                  onChange={(event) => {
                    setTarget(event.target.value);
                  }}
                  className="h-8 min-w-0 rounded-md border border-input bg-card px-2 text-[13px] text-foreground hover:border-foreground"
                >
                  {running.map((account) => (
                    <option key={account.username} value={account.username}>
                      {account.personaName ?? account.username}
                    </option>
                  ))}
                </select>
              </label>
              {claimable > 0 ? (
                /* The dashboard's one primary action: there is something to claim. */
                <Button
                  size="sm"
                  variant="primary"
                  pending={busy === "claim"}
                  disabled={busy !== null}
                  onClick={() => void claim(targetAccount.username)}
                >
                  Claim all ({claimable} on {targetAccount.personaName ?? targetAccount.username})
                </Button>
              ) : (
                <span className="text-[13px] text-muted-foreground">All in library</span>
              )}
            </>
          )}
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
        <ul aria-label="Free games" className="shelf-row items-start">
          {games.map((game, index) => (
            <li key={game.appId}>
              <FreeGameTile game={game} index={index} owned={targetOwned.includes(game.appId)} />
            </li>
          ))}
        </ul>
      )}

      <label className="flex items-start gap-2 text-[13px] text-muted-foreground">
        <input
          type="checkbox"
          checked={autoClaim}
          onChange={(event) => void toggleAutoClaim(event.target.checked)}
          className="mt-0.5 size-4 shrink-0 accent-[var(--foreground)]"
        />
        Auto-add free games and DLC to every account (stopped ones at their next start)
      </label>
    </Shelf>
  );
}
