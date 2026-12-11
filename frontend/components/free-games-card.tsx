"use client";

import { useEffect, useState } from "react";
import { Gift, RefreshCw } from "lucide-react";

import {
  claimFreeGames,
  listFreeGames,
  refreshFreeGames,
  setFreeGamesAutoClaim,
  type Account,
  type FreeGame,
} from "@/lib/api";
import { GameCapsule } from "@/components/game-capsule";
import { Button } from "@/components/ui/button";

function GameRow({ game }: { game: FreeGame }): React.JSX.Element {
  return (
    <li className="flex items-center gap-3 border-b border-divider px-3 py-2 last:border-b-0">
      <GameCapsule appId={game.appId} className="h-[34px] w-[72px]" />
      <a
        href={`https://store.steampowered.com/app/${game.appId}`}
        target="_blank"
        rel="noreferrer"
        className="min-w-0 flex-1 truncate hover:underline"
      >
        {game.name}
      </a>
      <span
        className="hidden shrink-0 text-[13px] whitespace-nowrap text-muted-foreground xs:inline"
        title={
          game.permanentlyFree
            ? "Can be claimed from here"
            : game.packageId
              ? "Giveaway — claimed through the store with its free package"
              : "Store-side giveaway with no free package listed — take it from the store page"
        }
      >
        {game.permanentlyFree
          ? "Free-to-play"
          : game.packageId
            ? "Free to keep"
            : "Free to keep · store only"}
      </span>
    </li>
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
    <section aria-labelledby="free-games-heading" className="flex flex-col gap-2.5">
      <div className="flex flex-wrap items-center gap-2">
        <h2
          id="free-games-heading"
          className="flex flex-1 items-center gap-2 text-base font-semibold whitespace-nowrap"
        >
          <Gift className="size-4 shrink-0 text-muted-foreground" aria-hidden />
          Free right now
          <span className="font-normal text-muted-foreground">{games.length}</span>
        </h2>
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

      {games.length === 0 ? (
        <p className="rounded-lg border border-border bg-card px-3 py-2.5 text-[13px] text-muted-foreground">
          Nothing free at the moment. The store is swept a few times a day.
        </p>
      ) : (
        <ul className="max-h-64 overflow-y-auto rounded-lg border border-border bg-card">
          {games.map((game) => (
            <GameRow key={game.appId} game={game} />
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
        Auto-add newly free games (free-to-play and free-to-keep) to every running account
      </label>

      <p role="status" className="text-[13px] text-muted-foreground empty:hidden">
        {message}
      </p>
    </section>
  );
}
