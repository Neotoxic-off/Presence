"use client";

import { useEffect, useState } from "react";
import Link from "next/link";
import { useParams } from "next/navigation";
import { ArrowLeft, Pencil, Play, Square } from "lucide-react";

import {
  startAccount,
  stopAccount,
  updateAccount,
  type Account,
  type AccountStatus,
} from "@/lib/api";
import { formatHours } from "@/lib/format";
import { AccountForm } from "@/components/account-form";
import { GameCapsule } from "@/components/game-capsule";
import { ScheduleGrid } from "@/components/schedule-grid";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Card, CardContent } from "@/components/ui/card";
import { Input } from "@/components/ui/input";

const RETRY_DELAY_MS = 5000;

const STATUS_VARIANTS: Record<
  AccountStatus,
  "default" | "success" | "warning" | "destructive" | "muted"
> = {
  InGame: "success",
  Connecting: "warning",
  Authenticating: "warning",
  Paused: "muted",
  PlayingElsewhere: "default",
  InUseElsewhere: "default",
  Error: "destructive",
  Stopped: "muted",
};

const STATUS_LABELS: Record<AccountStatus, string> = {
  InGame: "In-Game",
  Connecting: "Connecting",
  Authenticating: "Authenticating",
  Paused: "Paused (human break)",
  PlayingElsewhere: "Playing elsewhere",
  InUseElsewhere: "In use",
  Error: "Error",
  Stopped: "Stopped",
};

function HumanizeControl({
  username,
  initial,
  onError,
}: {
  username: string;
  initial: number;
  onError: (message: string) => void;
}) {
  const [value, setValue] = useState(String(initial));
  const [saving, setSaving] = useState(false);
  const dirty = (Number(value) || 0) !== initial;

  async function save() {
    setSaving(true);
    try {
      await updateAccount(username, {
        humanizeHours: Math.min(Math.max(Number(value) || 0, 0), 20),
      });
    } catch (err) {
      onError(err instanceof Error ? err.message : "Request failed");
    } finally {
      setSaving(false);
    }
  }

  return (
    <Card className="rise-in">
      <CardContent className="flex flex-wrap items-center justify-between gap-3 p-5">
      <div>
        <p className="text-[11px] font-medium uppercase tracking-[0.2em] text-muted-foreground">
          Human breaks
        </p>
        <p className="mt-1 text-xs text-muted-foreground">
          Sleep window + random daytime breaks, per account. 0 = always on.
        </p>
      </div>
      <div className="flex items-center gap-2 text-sm text-muted-foreground">
        <Input
          type="number"
          min={0}
          max={20}
          step={0.5}
          value={value}
          onChange={(event) => setValue(event.target.value)}
          className="h-8 w-20"
        />
        h / day
        <Button size="sm" onClick={() => void save()} disabled={!dirty || saving}>
          {saving ? "Saving…" : "Save"}
        </Button>
      </div>
      </CardContent>
    </Card>
  );
}

function DailyChart({ daily }: { daily: { date: string; minutes: number }[] }) {
  const max = Math.max(...daily.map((day) => day.minutes), 1);

  return (
    <Card className="rise-in">
      <CardContent className="p-5">
        <p className="text-[11px] font-medium uppercase tracking-[0.2em] text-muted-foreground">
          Emulated time — last 14 days
        </p>
        <div className="mt-4 flex h-28 items-end gap-1.5">
          {daily.map((day) => (
            <div key={day.date} className="flex h-full flex-1 items-end">
              <div
                title={`${day.date} — ${formatHours(day.minutes)}`}
                className={
                  day.minutes > 0
                    ? "w-full rounded-t-[3px] bg-primary/70 transition-colors hover:bg-primary"
                    : "w-full rounded-t-[3px] bg-secondary/80"
                }
                style={{
                  height:
                    day.minutes > 0
                      ? `${Math.max(6, (day.minutes / max) * 100)}%`
                      : "3px",
                }}
              />
            </div>
          ))}
        </div>
        <div className="mt-2 flex justify-between text-[10px] text-muted-foreground">
          <span>{daily[0]?.date.slice(5)}</span>
          <span>{daily[daily.length - 1]?.date.slice(5)}</span>
        </div>
      </CardContent>
    </Card>
  );
}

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
  // Frozen copy while editing, so live SSE pushes don't reset the form fields.
  const [editTarget, setEditTarget] = useState<Account | null>(null);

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
              {/* eslint-disable-next-line @next/next/no-img-element */}
              <img
                src={`/api/players/${encodeURIComponent(account.username)}/avatar`}
                alt=""
                className="size-16 shrink-0 rounded-full border border-border/60 object-cover"
                onError={(event) => {
                  event.currentTarget.style.display = "none";
                }}
              />
              <GameCapsule
                key={account.appId}
                appId={account.appId}
                className="h-16 w-[170px]"
              />
              <div className="min-w-0 flex-1">
                <h1 className="truncate text-xl font-semibold tracking-tight">
                  {account.personaName ?? account.username}
                </h1>
                <p className="mt-0.5 text-sm text-muted-foreground">
                  {account.gameName ? `${account.gameName} · ` : ""}App{" "}
                  {account.appId}
                </p>
              </div>
              <Badge variant={STATUS_VARIANTS[account.status]}>
                {STATUS_LABELS[account.status]}
              </Badge>
              <Button
                size="icon"
                variant="ghost"
                aria-label="Edit account"
                title="Edit account"
                onClick={() =>
                  setEditTarget((current) => (current ? null : account))
                }
              >
                <Pencil />
              </Button>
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

            {editTarget && (
              <AccountForm
                editing={editTarget}
                onSaved={() => setEditTarget(null)}
                onCancelEdit={() => setEditTarget(null)}
              />
            )}

            {account.lastError && (
              <p className="rounded-md border border-destructive/40 bg-destructive/10 px-4 py-2 text-sm text-destructive">
                {account.lastError}
              </p>
            )}

            <div className="grid grid-cols-1 gap-4 sm:grid-cols-3">
              <StatTile
                label="Emulated by Presence"
                value={formatHours(account.emulatedMinutes)}
                hint={
                  account.goalHours > 0
                    ? `${Math.min(100, (account.emulatedMinutes / (account.goalHours * 60)) * 100).toFixed(0)} % of the ${account.goalHours} h goal`
                    : "Time announced in-game by this app"
                }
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

            <HumanizeControl
              key={`${account.username}-${account.humanizeHours}`}
              username={account.username}
              initial={account.humanizeHours}
              onError={setError}
            />

            <DailyChart daily={account.daily} />

            <ScheduleGrid
              key={account.username}
              username={account.username}
              initial={account.weeklySchedule}
              onError={setError}
            />

            <div className="grid grid-cols-2 gap-4 sm:grid-cols-4">
              <StatTile
                label="Connections"
                value={String(account.counters.connects)}
              />
              <StatTile label="Logins" value={String(account.counters.auths)} />
              <StatTile
                label="Disconnects"
                value={String(account.counters.disconnects)}
              />
              <StatTile
                label="Session conflicts"
                value={String(account.counters.sessionConflicts)}
              />
            </div>

            {account.emulatedByGame.length > 0 && (
              <Card className="rise-in">
                <CardContent className="space-y-3 p-5">
                  <p className="text-[11px] font-medium uppercase tracking-[0.2em] text-muted-foreground">
                    Emulated per game
                  </p>
                  {account.emulatedByGame.map((game) => {
                    const maxMinutes = account.emulatedByGame[0].minutes || 1;
                    return (
                      <div key={game.appId} className="flex items-center gap-3">
                        <GameCapsule
                          appId={game.appId}
                          className="h-8 w-[84px]"
                        />
                        <div className="min-w-0 flex-1">
                          <div className="flex items-baseline justify-between gap-3">
                            <p className="truncate text-sm">
                              {game.name ?? `App ${game.appId}`}
                            </p>
                            <p className="text-xs tabular-nums text-muted-foreground">
                              {formatHours(game.minutes)}
                            </p>
                          </div>
                          <div className="mt-1 h-1 rounded bg-secondary/80">
                            <div
                              className="h-1 rounded bg-primary/70"
                              style={{
                                width: `${Math.max(2, (game.minutes / maxMinutes) * 100)}%`,
                              }}
                            />
                          </div>
                        </div>
                      </div>
                    );
                  })}
                </CardContent>
              </Card>
            )}
          </>
        )}
      </main>
    </div>
  );
}
