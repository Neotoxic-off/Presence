"use client";

import { useEffect, useState } from "react";
import Link from "next/link";
import { useParams } from "next/navigation";
import { ArrowLeft, Play, Square } from "lucide-react";

import {
  startAccount,
  stopAccount,
  type Account,
  type AccountStatus,
} from "@/lib/api";
import { formatHours } from "@/lib/format";
import { GameCapsule } from "@/components/game-capsule";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Card, CardContent } from "@/components/ui/card";

const RETRY_DELAY_MS = 5000;

const STATUS_VARIANTS: Record<
  AccountStatus,
  "default" | "success" | "warning" | "destructive" | "muted"
> = {
  InGame: "default",
  Connecting: "warning",
  Authenticating: "warning",
  InUseElsewhere: "warning",
  Error: "destructive",
  Stopped: "muted",
};

const STATUS_LABELS: Record<AccountStatus, string> = {
  InGame: "In-Game",
  Connecting: "Connecting",
  Authenticating: "Authenticating",
  InUseElsewhere: "In use elsewhere — retrying every 5 min",
  Error: "Error",
  Stopped: "Stopped",
};

interface StatTileProps {
  label: string;
  value: string;
  hint?: string;
}

function StatTile({ label, value, hint }: StatTileProps) {
  return (
    <Card className="rise-in">
      <CardContent className="space-y-1 p-5">
        <p className="text-[11px] font-medium uppercase tracking-[0.2em] text-muted-foreground">
          {label}
        </p>
        <p className="text-2xl font-semibold tabular-nums">{value}</p>
        {hint && <p className="text-xs text-muted-foreground">{hint}</p>}
      </CardContent>
    </Card>
  );
}

export default function AccountDashboard() {
  const params = useParams<{ username: string }>();
  const username = decodeURIComponent(params.username);

  const [account, setAccount] = useState<Account | null>(null);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    let source: EventSource | null = null;
    let retryTimer: ReturnType<typeof setTimeout> | undefined;
    let closed = false;

    function connect() {
      source = new EventSource("/api/accounts/stream");
      source.onmessage = (event) => {
        const accounts = JSON.parse(event.data) as Account[];
        setAccount(
          accounts.find(
            (candidate) =>
              candidate.username.toLowerCase() === username.toLowerCase(),
          ) ?? null,
        );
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
  }, [username]);

  async function run(action: () => Promise<void>) {
    try {
      await action();
    } catch (err) {
      setError(err instanceof Error ? err.message : "Request failed");
    }
  }

  const running =
    account !== null &&
    account.status !== "Stopped" &&
    account.status !== "Error";

  const steamMinutes = account?.steamPlaytimeMinutes ?? null;
  const emulatedShare =
    account && steamMinutes !== null && steamMinutes > 0
      ? Math.min(100, (account.emulatedMinutes / steamMinutes) * 100)
      : null;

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
          <Link
            href="/"
            className="flex items-center gap-1.5 text-[11px] uppercase tracking-[0.2em] text-muted-foreground transition-colors hover:text-foreground"
          >
            <ArrowLeft className="size-3.5" /> All accounts
          </Link>
        </div>
      </header>

      <main className="mx-auto max-w-4xl space-y-6 px-6 py-10">
        {error && (
          <p className="rounded-md border border-destructive/40 bg-destructive/10 px-4 py-2 text-sm text-destructive">
            {error}
          </p>
        )}

        {account === null ? (
          <p className="text-sm text-muted-foreground">
            {error ? "" : `Loading '${username}'…`}
          </p>
        ) : (
          <>
            <div className="rise-in flex flex-wrap items-center gap-5">
              <GameCapsule
                key={account.appId}
                appId={account.appId}
                className="h-16 w-[170px]"
              />
              <div className="min-w-0 flex-1">
                <h1 className="truncate text-xl font-semibold tracking-tight">
                  {account.username}
                </h1>
                <p className="mt-0.5 text-sm text-muted-foreground">
                  {account.gameName ?? `App ${account.appId}`}
                  <span className="mx-1.5">·</span>
                  {account.autoStart ? "Auto-start" : "Manual"}
                </p>
              </div>
              <Badge variant={STATUS_VARIANTS[account.status]}>
                {STATUS_LABELS[account.status]}
              </Badge>
              {running ? (
                <Button
                  variant="secondary"
                  onClick={() => void run(() => stopAccount(account.username))}
                >
                  <Square /> Stop
                </Button>
              ) : (
                <Button
                  onClick={() => void run(() => startAccount(account.username))}
                >
                  <Play /> Start
                </Button>
              )}
            </div>

            {account.lastError && (
              <p className="rounded-md border border-destructive/40 bg-destructive/10 px-4 py-2 text-sm text-destructive">
                {account.lastError}
              </p>
            )}

            <div className="grid grid-cols-1 gap-4 sm:grid-cols-3">
              <StatTile
                label="Emulated by Presence"
                value={formatHours(account.emulatedMinutes)}
                hint="Time announced in-game by this app"
              />
              <StatTile
                label="Total on Steam"
                value={steamMinutes === null ? "—" : formatHours(steamMinutes)}
                hint={
                  steamMinutes === null
                    ? "Available once the account is connected"
                    : "Steam playtime for this game, all sources"
                }
              />
              <StatTile
                label="Emulated share"
                value={
                  emulatedShare === null ? "—" : `${emulatedShare.toFixed(0)} %`
                }
                hint="Part of the Steam total added by Presence"
              />
            </div>
          </>
        )}
      </main>
    </div>
  );
}
