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
import { GameCapsule } from "@/components/game-capsule";
import { GameTile, Shelf, TileBadge } from "@/components/game-tile";
import { Button } from "@/components/ui/button";

/** How a free game is claimed: the corner pill's words, tone and hint. */
function claimKind(game: FreeGame): {
  label: string;
  tone: "live" | "mint" | "peach";
  hint: string;
} {
  if (game.permanentlyFree) {
    return { label: "Free-to-play", tone: "live", hint: "Can be claimed from here" };
  }
  if (game.packageId) {
    return {
      label: "Free to keep",
      tone: "mint",
      hint: "Giveaway — claimed through the store with its free package",
    };
  }
  return {
    label: "Store only",
    tone: "peach",
    hint: "Store-side giveaway with no free package listed — take it from the store page",
  };
}

function FreeGameTile({ game }: { game: FreeGame }): React.JSX.Element {
  const kind = claimKind(game);
  return (
    <GameTile
      size="small"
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

/**
 * Games that cost nothing right now, found by the backend's store sweep, with
 * a one-click claim on a running account. Free-to-play licences come over the
 * client session, free-to-keep promotions through the store with their free
 * package; a promotion without one has to be taken from the store page.
 */
export function FreeGamesCard({ accounts }: { accounts: Account[] }): React.JSX.Element | null {
  const [games, setGames] = useState<FreeGame[] | null>(null);
  const [autoClaim, setAutoClaim] = useState(false);
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState<string | null>(null);
  const [target, setTarget] = useState("");

  const running = accounts.filter(
    (account) => account.status !== "Stopped" && account.status !== "Error",
  );

  useEffect(() => {
    listFreeGames().then(
      (response) => {
        setGames(response.games);
        setAutoClaim(response.autoClaim);
      },
      () => {
        setGames([]);
      },
    );
  }, []);

  async function run(action: () => Promise<void>): Promise<void> {
    setBusy(true);
    setMessage(null);
    try {
      await action();
    } catch (err) {
      setMessage(err instanceof Error ? err.message : "Request failed");
    } finally {
      setBusy(false);
    }
  }

  async function claim(): Promise<void> {
    const username = target || running[0]?.username;
    if (!username) {
      return;
    }
    // The backend names the account, what landed, and why the rest did not —
    // a count here would imply store-only giveaways reached the account.
    const result = await claimFreeGames(username);
    setMessage(result.message);
  }

  async function toggleAutoClaim(enabled: boolean): Promise<void> {
    setAutoClaim(enabled);
    try {
      const response = await setFreeGamesAutoClaim(enabled);
      setAutoClaim(response.autoClaim);
    } catch (err) {
      setAutoClaim(!enabled);
      setMessage(err instanceof Error ? err.message : "Could not save the setting");
    }
  }

  // Shown even with an empty list, so the auto-claim toggle stays reachable
  // between giveaways; only the very first load hides the card.
  if (games === null) {
    return null;
  }

  return (
    <Shelf
      id="free-games-heading"
      title={
        <>
          Free right now
          <span className="font-normal text-muted-foreground">{games.length}</span>
        </>
      }
      actions={
        <div className="flex flex-wrap items-center gap-2">
          {running.length > 0 && games.length > 0 && (
            <>
              <label className="flex min-w-0 items-center gap-1.5 text-[13px] text-muted-foreground">
                Claim on
                <select
                  value={target || (running[0]?.username ?? "")}
                  onChange={(event) => {
                    setTarget(event.target.value);
                  }}
                  className="h-8 min-w-0 rounded-md border border-input bg-card px-2 text-[13px] text-foreground hover:border-meter"
                >
                  {running.map((account) => (
                    <option key={account.username} value={account.username}>
                      {account.personaName ?? account.username}
                    </option>
                  ))}
                </select>
              </label>
              <Button size="sm" disabled={busy} onClick={() => void run(claim)}>
                Claim all
              </Button>
            </>
          )}
          <Button
            size="icon"
            variant="outline"
            aria-label="Sweep the store now"
            title="Sweep the store now (takes about a minute)"
            disabled={busy}
            onClick={() =>
              void run(async () => {
                setGames((await refreshFreeGames()).games);
              })
            }
          >
            <RefreshCw />
          </Button>
        </div>
      }
    >
      {games.length === 0 ? (
        <p className="rounded-lg border border-border bg-card px-3 py-2.5 text-[13px] text-muted-foreground">
          Nothing free at the moment. The store is swept a few times a day.
        </p>
      ) : (
        <ul aria-label="Free games" className="shelf-row">
          {games.map((game) => (
            <li key={game.appId}>
              <FreeGameTile game={game} />
            </li>
          ))}
        </ul>
      )}

      <label className="flex items-start gap-2 text-[13px] text-muted-foreground">
        <input
          type="checkbox"
          checked={autoClaim}
          onChange={(event) => void toggleAutoClaim(event.target.checked)}
          className="mt-0.5 size-4 shrink-0 accent-[var(--primary)]"
        />
        Auto-add free games and DLC to every account (stopped ones at their next start)
      </label>

      <p role="status" className="text-[13px] text-muted-foreground empty:hidden">
        {message}
      </p>
    </Shelf>
  );
}
