"use client";

import { useEffect, useState } from "react";
import { LogOut } from "lucide-react";

import { type Account } from "@/lib/api";
import { formatHours } from "@/lib/format";
import { Button } from "@/components/ui/button";
import { Card, CardContent } from "@/components/ui/card";
import { AccountForm } from "@/components/account-form";
import { AccountsTable } from "@/components/accounts-table";

const RETRY_DELAY_MS = 5000;

export default function Home() {
  const [accounts, setAccounts] = useState<Account[] | null>(null);
  const [editing, setEditing] = useState<Account | null>(null);
  const [error, setError] = useState<string | null>(null);

  // Live status over server-sent events; the backend pushes on every change.
  useEffect(() => {
    let source: EventSource | null = null;
    let retryTimer: ReturnType<typeof setTimeout> | undefined;
    let closed = false;

    function connect() {
      source = new EventSource("/api/accounts/stream");
      source.onmessage = (event) => {
        setAccounts(JSON.parse(event.data) as Account[]);
        setError(null);
      };
      source.onerror = () => {
        source?.close();
        if (!closed) {
          setError("Connection lost — reconnecting…");
          retryTimer = setTimeout(connect, RETRY_DELAY_MS);
        }
      };
    }

    connect();
    return () => {
      closed = true;
      source?.close();
      if (retryTimer) {
        clearTimeout(retryTimer);
      }
    };
  }, []);

  const accountCount = accounts?.length ?? 0;
  const inGame =
    accounts?.filter((account) => account.status === "InGame").length ?? 0;

  const totalEmulated =
    accounts?.reduce((sum, account) => sum + account.emulatedMinutes, 0) ?? 0;

  const todayEmulated =
    accounts?.reduce(
      (sum, account) =>
        sum + (account.daily[account.daily.length - 1]?.minutes ?? 0),
      0,
    ) ?? 0;

  const gameTotals = new Map<number, number>();
  const gameNames = new Map<number, string>();
  accounts?.forEach((account) =>
    account.emulatedByGame.forEach((game) => {
      gameTotals.set(game.appId, (gameTotals.get(game.appId) ?? 0) + game.minutes);
      if (game.name) {
        gameNames.set(game.appId, game.name);
      }
    }),
  );
  const topGame = [...gameTotals.entries()].sort((a, b) => b[1] - a[1])[0];
  const topGameName = topGame
    ? (gameNames.get(topGame[0]) ?? `App ${topGame[0]}`)
    : null;

  const globalDaily = new Map<string, number>();
  accounts?.forEach((account) =>
    account.daily.forEach((day) =>
      globalDaily.set(day.date, (globalDaily.get(day.date) ?? 0) + day.minutes),
    ),
  );
  const dailyEntries = [...globalDaily.entries()].sort((a, b) =>
    a[0].localeCompare(b[0]),
  );
  const dailyMax = Math.max(...dailyEntries.map(([, minutes]) => minutes), 1);

  return (
    <div className="min-h-dvh">
      <header className="sticky top-0 z-10 border-b border-border/70 bg-background/85 backdrop-blur">
        <div className="mx-auto flex h-14 max-w-4xl items-center justify-between px-6">
          <div className="flex items-center gap-3">
            <span className="glow-dot size-2 rounded-full bg-primary" aria-hidden />
            <span className="text-sm font-semibold uppercase tracking-[0.35em]">
              Presence
            </span>
          </div>
          <div className="flex items-center gap-4">
            <p className="text-[11px] uppercase tracking-[0.2em] text-muted-foreground">
              {accountCount} account{accountCount === 1 ? "" : "s"}
              <span className="mx-2 text-border">/</span>
              <span className={inGame > 0 ? "text-success" : undefined}>
                {inGame} in-game
              </span>
            </p>
            <Button
              size="icon"
              variant="ghost"
              aria-label="Sign out"
              title="Sign out"
              onClick={() => {
                void fetch("/auth/logout", { method: "POST" }).then(() => {
                  window.location.href = "/login";
                });
              }}
            >
              <LogOut />
            </Button>
          </div>
        </div>
      </header>

      <main className="mx-auto max-w-4xl space-y-6 px-6 py-10">
        {error && (
          <p className="rounded-md border border-destructive/40 bg-destructive/10 px-4 py-2 text-sm text-destructive">
            {error}
          </p>
        )}

        {accounts !== null && accounts.length > 0 && (
          <div className="grid grid-cols-2 gap-4 sm:grid-cols-4">
            <Card className="rise-in">
              <CardContent className="space-y-1 p-5">
                <p className="text-[11px] font-medium uppercase tracking-[0.2em] text-muted-foreground">
                  Total emulated
                </p>
                <p className="text-2xl font-semibold tabular-nums">
                  {formatHours(totalEmulated)}
                </p>
              </CardContent>
            </Card>
            <Card className="rise-in">
              <CardContent className="space-y-1 p-5">
                <p className="text-[11px] font-medium uppercase tracking-[0.2em] text-muted-foreground">
                  Today
                </p>
                <p className="text-2xl font-semibold tabular-nums">
                  {formatHours(todayEmulated)}
                </p>
              </CardContent>
            </Card>
            <Card className="rise-in">
              <CardContent className="space-y-1 p-5">
                <p className="text-[11px] font-medium uppercase tracking-[0.2em] text-muted-foreground">
                  In-game now
                </p>
                <p className="text-2xl font-semibold tabular-nums">
                  {inGame}
                  <span className="text-sm text-muted-foreground"> / {accountCount}</span>
                </p>
              </CardContent>
            </Card>
            <Card className="rise-in">
              <CardContent className="space-y-1 p-5">
                <p className="text-[11px] font-medium uppercase tracking-[0.2em] text-muted-foreground">
                  Top game
                </p>
                <p className="truncate text-2xl font-semibold">
                  {topGameName ?? "—"}
                </p>
                {topGame && (
                  <p className="text-xs text-muted-foreground">
                    {formatHours(topGame[1])} emulated
                    {topGameName?.startsWith("App ") ? "" : ` · App ${topGame[0]}`}
                  </p>
                )}
              </CardContent>
            </Card>
            <Card className="rise-in col-span-2 sm:col-span-4">
              <CardContent className="p-5">
                <p className="text-[11px] font-medium uppercase tracking-[0.2em] text-muted-foreground">
                  All accounts — last 14 days
                </p>
                <div className="mt-3 flex h-16 items-end gap-1.5">
                  {dailyEntries.map(([date, minutes]) => (
                    <div key={date} className="flex h-full flex-1 items-end">
                      <div
                        title={`${date} — ${formatHours(minutes)}`}
                        className={
                          minutes > 0
                            ? "w-full rounded-t-[3px] bg-primary/70 transition-colors hover:bg-primary"
                            : "w-full rounded-t-[3px] bg-secondary/80"
                        }
                        style={{
                          height:
                            minutes > 0
                              ? `${Math.max(8, (minutes / dailyMax) * 100)}%`
                              : "3px",
                        }}
                      />
                    </div>
                  ))}
                </div>
              </CardContent>
            </Card>
          </div>
        )}

        <AccountForm
          editing={editing}
          onSaved={() => setEditing(null)}
          onCancelEdit={() => setEditing(null)}
        />

        <AccountsTable
          accounts={accounts}
          onEdit={setEditing}
          onError={setError}
        />
      </main>
    </div>
  );
}
