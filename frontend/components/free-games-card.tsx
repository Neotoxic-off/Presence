"use client";

import { useCallback, useEffect, useState } from "react";
import { Gift, RefreshCw } from "lucide-react";

import {
  claimFreeGames,
  listFreeGames,
  refreshFreeGames,
  type Account,
  type FreeGame,
} from "@/lib/api";
import { GameCapsule } from "@/components/game-capsule";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Card, CardContent } from "@/components/ui/card";

function GameRow({ game }: { game: FreeGame }) {
  return (
    <li className="flex items-center gap-3">
      <GameCapsule appId={game.appId} className="h-8 w-[84px]" />
      <a
        href={`https://store.steampowered.com/app/${game.appId}`}
        target="_blank"
        rel="noreferrer"
        className="min-w-0 flex-1 truncate text-sm hover:text-primary hover:underline"
      >
        {game.name}
      </a>
      <Badge
        variant={game.permanentlyFree ? "muted" : "success"}
        className="hidden shrink-0 xs:inline-flex"
      >
        {game.permanentlyFree ? "Free-to-play" : "Free to keep"}
      </Badge>
    </li>
  );
}

/**
 * Games that cost nothing right now, found by the backend's store sweep, with
 * a one-click claim on a running account. Steam grants the ones whose licence
 * is free on demand; store-only promotions show up here but have to be taken
 * from the real client.
 */
export function FreeGamesCard({ accounts }: { accounts: Account[] }) {
  const [games, setGames] = useState<FreeGame[] | null>(null);
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState<string | null>(null);
  const [target, setTarget] = useState("");

  const running = accounts.filter(
    (account) => account.status !== "Stopped" && account.status !== "Error",
  );

  const load = useCallback(async () => {
    try {
      setGames((await listFreeGames()).games);
    } catch {
      setGames([]);
    }
  }, []);

  useEffect(() => {
    void load();
  }, [load]);

  async function run(action: () => Promise<void>) {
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

  async function claim() {
    const username = target || running[0]?.username;
    if (!username) {
      return;
    }
    const result = await claimFreeGames(username);
    setMessage(
      result.granted.length > 0
        ? `${result.granted.length} game(s) added to ${username}.`
        : result.message,
    );
  }

  if (games === null || games.length === 0) {
    return null;
  }

  return (
    <Card className="rise-in">
      <CardContent className="space-y-3 p-4 sm:p-5">
        <div className="flex flex-wrap items-center justify-between gap-x-3 gap-y-2">
          <p className="flex items-center gap-1.5 text-[11px] font-medium uppercase tracking-[0.2em] text-muted-foreground">
            <Gift className="size-3.5" /> Free right now · {games.length}
          </p>
          <div className="flex flex-1 items-center justify-end gap-2">
            {running.length > 0 && (
              <>
                <select
                  value={target || running[0].username}
                  onChange={(event) => setTarget(event.target.value)}
                  aria-label="Account to claim on"
                  className="h-8 min-w-0 flex-1 rounded-md border border-input bg-background px-2 text-xs text-foreground shadow-sm focus-visible:outline-none focus-visible:ring-1 focus-visible:ring-ring sm:flex-none"
                >
                  {running.map((account) => (
                    <option key={account.username} value={account.username}>
                      {account.personaName ?? account.username}
                    </option>
                  ))}
                </select>
                <Button size="sm" disabled={busy} onClick={() => void run(claim)}>
                  Claim all
                </Button>
              </>
            )}
            <Button
              size="icon"
              variant="ghost"
              aria-label="Sweep the store now"
              title="Sweep the store now (takes about a minute)"
              disabled={busy}
              onClick={() => void run(async () => setGames((await refreshFreeGames()).games))}
            >
              <RefreshCw />
            </Button>
          </div>
        </div>

        <ul className="max-h-64 space-y-2 overflow-y-auto pr-1">
          {games.map((game) => (
            <GameRow key={game.appId} game={game} />
          ))}
        </ul>

        {message && <p className="text-xs text-muted-foreground">{message}</p>}
      </CardContent>
    </Card>
  );
}
