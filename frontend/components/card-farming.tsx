"use client";

import { useState } from "react";
import { Layers } from "lucide-react";

import { MAX_FARMED_APPS, updateAccount, type Account } from "@/lib/api";
import { GameCapsule } from "@/components/game-capsule";
import { Card, CardContent } from "@/components/ui/card";

function farmStatus(enabled: boolean, account: Account): string {
  const drops = account.cardDrops;
  if (!enabled) {
    return `Idles the games that still drop trading cards, up to ${MAX_FARMED_APPS} at once, instead of the configured games and their goals.`;
  }
  if (drops === null) {
    return "Reading the badges page — the first check runs about 30 s after the account is online.";
  }
  if (drops.length === 0) {
    return "No card drops remaining — farming stopped, back to the configured games.";
  }
  const total = drops.reduce((sum, game) => sum + game.dropsRemaining, 0);
  const maxFarmed = account.customGameTitle ? MAX_FARMED_APPS - 1 : MAX_FARMED_APPS;
  return `Farming ${Math.min(drops.length, maxFarmed)} game(s) · ${total} drop(s) left · re-checked every 20-30 min`;
}

/**
 * Card-drop farming toggle. While on, the backend reads the account's badges
 * page and announces the games that still drop trading cards.
 */
export function CardFarming({
  account,
  onError,
}: {
  account: Account;
  onError: (message: string) => void;
}) {
  const [enabled, setEnabled] = useState(account.farmCards);
  const [saving, setSaving] = useState(false);

  async function toggle(next: boolean) {
    setEnabled(next);
    setSaving(true);
    try {
      await updateAccount(account.username, { farmCards: next });
    } catch (err) {
      setEnabled(!next);
      onError(err instanceof Error ? err.message : "Could not save the setting");
    } finally {
      setSaving(false);
    }
  }

  const drops = enabled ? (account.cardDrops ?? []) : [];

  return (
    <Card className="rise-in">
      <CardContent className="space-y-3 p-4 sm:p-5">
        <div className="flex flex-wrap items-center justify-between gap-3">
          <div className="min-w-0">
            <p className="flex items-center gap-1.5 text-[11px] font-medium uppercase tracking-[0.2em] text-muted-foreground">
              <Layers className="size-3.5" /> Card drops
            </p>
            <p className="mt-1 text-xs text-muted-foreground">{farmStatus(enabled, account)}</p>
          </div>
          <label className="flex items-center gap-2 text-xs text-muted-foreground">
            <input
              type="checkbox"
              checked={enabled}
              disabled={saving}
              onChange={(event) => void toggle(event.target.checked)}
            />
            Farm card drops
          </label>
        </div>

        {drops.length > 0 && (
          <ul className="max-h-48 space-y-2 overflow-y-auto pr-1">
            {drops.map((game) => (
              <li key={game.appId} className="flex items-center gap-3">
                <GameCapsule appId={game.appId} className="h-8 w-[84px]" />
                <a
                  href={`https://store.steampowered.com/app/${game.appId}`}
                  target="_blank"
                  rel="noreferrer"
                  className="min-w-0 flex-1 truncate text-sm tabular-nums hover:text-primary hover:underline"
                >
                  {game.dropsRemaining} drop(s) left
                </a>
              </li>
            ))}
          </ul>
        )}
      </CardContent>
    </Card>
  );
}
