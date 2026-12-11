"use client";

import { useEffect, useState } from "react";
import Link from "next/link";
import { useParams } from "next/navigation";
import { ArrowLeft, Gamepad2, Moon, Pause, Pencil, Play, Square } from "lucide-react";

import {
  pauseAccount,
  resumeAccount,
  startAccount,
  stopAccount,
  updateAccount,
  type Account,
  type AccountStatus,
  type BehaviorProfile,
} from "@/lib/api";
import { demoAccount, demoEnabled, isDemoAccount } from "@/lib/demo";
import { formatHours } from "@/lib/format";
import { AccountForm } from "@/components/account-form";
import { Achievements } from "@/components/achievements";
import { GameCatalog } from "@/components/game-catalog";
import { GameGoals } from "@/components/game-goals";
import { FreeLicenses } from "@/components/free-licenses";
import { CardFarming } from "@/components/card-farming";
import { TokenPill, tokenHint } from "@/components/token-pill";
import { HealthPills } from "@/components/health-pills";
import { GameCapsule } from "@/components/game-capsule";
import { PlayerAvatar } from "@/components/player-avatar";
import { TrendChart } from "@/components/trend-chart";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Card, CardContent } from "@/components/ui/card";
import { Pill } from "@/components/ui/pill";
import { Tabs } from "@/components/ui/tabs";
import { PersonaPill } from "@/components/persona-pill";

const RETRY_DELAY_MS = 5000;

type Tab = "overview" | "achievements" | "games" | "session";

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

const PROFILE_HINTS: Record<BehaviorProfile, string> = {
  Custom: "Downtime driven by the hours set on the edit form. 0 = always on.",
  Human: "Sleeps 8 h, works weekdays — plays ~4-7 h/day.",
  Nerd: "Sleeps late and short, meal breaks only — 8 h+ per day.",
  Shared: "Several people trading off — near 24/7 with short gaps.",
};

function ProfileControl({
  username,
  initial,
  onError,
}: {
  username: string;
  initial: BehaviorProfile;
  onError: (message: string) => void;
}) {
  const [value, setValue] = useState<BehaviorProfile>(initial);
  const [saving, setSaving] = useState(false);
  const dirty = value !== initial;

  async function save() {
    setSaving(true);
    try {
      await updateAccount(username, { profile: value });
    } catch (err) {
      onError(err instanceof Error ? err.message : "Request failed");
    } finally {
      setSaving(false);
    }
  }

  return (
    <Card className="rise-in">
      <CardContent className="flex flex-wrap items-center justify-between gap-3 p-4 sm:p-5">
        <div>
          <p className="text-[11px] font-medium uppercase tracking-[0.2em] text-muted-foreground">
            Play schedule
          </p>
          <p className="mt-1 text-xs text-muted-foreground">{PROFILE_HINTS[value]}</p>
        </div>
        <div className="flex w-full items-center gap-2 text-sm text-muted-foreground sm:w-auto">
          <select
            value={value}
            onChange={(event) => setValue(event.target.value as BehaviorProfile)}
            aria-label="Behavior profile"
            className="flex h-8 w-full min-w-0 flex-1 rounded-md border border-input bg-background px-3 py-1 text-sm text-foreground shadow-sm transition-colors focus-visible:outline-none focus-visible:ring-1 focus-visible:ring-ring sm:w-44 sm:flex-none"
          >
            <option value="Custom">Custom</option>
            <option value="Human">Human</option>
            <option value="Nerd">Nerd</option>
            <option value="Shared">Shared account</option>
          </select>
          <Button size="sm" onClick={() => void save()} disabled={!dirty || saving}>
            {saving ? "Saving…" : "Save"}
          </Button>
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
      <CardContent className="space-y-1 p-4 sm:p-5">
        <p className="text-[11px] font-medium uppercase tracking-[0.2em] text-muted-foreground">
          {label}
        </p>
        <p className="text-2xl font-bold tabular-nums">{value}</p>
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
  const [catalogOpen, setCatalogOpen] = useState(false);
  const [tab, setTab] = useState<Tab>("overview");

  useEffect(() => {
    let source: EventSource | null = null;
    let retryTimer: ReturnType<typeof setTimeout> | undefined;
    let closed = false;

    function connect() {
      source = new EventSource("/api/accounts/stream");
      source.onmessage = (event) => {
        const accounts = JSON.parse(event.data) as Account[];
        setAccount(
          // The demo account never reaches the stream: it is built here.
          isDemoAccount(username) && demoEnabled()
            ? demoAccount()
            : (accounts.find(
                (candidate) =>
                  candidate.username.toLowerCase() === username.toLowerCase(),
              ) ?? null),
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
        <div className="mx-auto flex h-14 max-w-4xl items-center justify-between gap-2 px-4 sm:px-6">
          <div className="flex min-w-0 items-center gap-2 sm:gap-3">
            <span className="glow-dot size-2 shrink-0 rounded-full bg-primary" aria-hidden />
            <span className="truncate text-xs font-semibold uppercase tracking-[0.2em] sm:text-sm sm:tracking-[0.35em]">
              Presence
            </span>
          </div>
          <Link
            href="/"
            className="flex shrink-0 items-center gap-1.5 text-[11px] uppercase tracking-[0.2em] text-muted-foreground transition-colors hover:text-foreground"
          >
            <ArrowLeft className="size-3.5" />
            <span className="hidden xs:inline">All accounts</span>
            <span className="xs:hidden">Back</span>
          </Link>
        </div>
      </header>

      <main className="mx-auto max-w-4xl space-y-4 px-4 py-6 sm:space-y-6 sm:px-6 sm:py-10">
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
            {/* Phone: avatar + capsule on one line, identity under it, actions
                last. From sm up the three blocks sit side by side. */}
            <div className="rise-in flex flex-wrap items-center gap-4 sm:gap-5">
              <PlayerAvatar
                username={account.username}
                name={account.personaName}
                className="size-14 shrink-0 border border-border/60 text-lg sm:size-16"
              />
              <GameCapsule
                key={account.appId}
                appId={account.appId}
                className="h-14 w-[150px] shrink-0 sm:h-16 sm:w-[170px]"
              />
              <div className="min-w-0 basis-full lg:flex-1 lg:basis-0">
                <div className="flex flex-wrap items-center gap-2.5">
                  <h1 className="min-w-0 truncate text-xl font-bold tracking-tight">
                    {account.personaName ?? account.username}
                  </h1>
                  <Badge
                    variant={STATUS_VARIANTS[account.status]}
                    className="shrink-0"
                  >
                    {STATUS_LABELS[account.status]}
                  </Badge>
                </div>
                {/* One pill per fact, and only facts the tiles below don't already
                    repeat: what it plays, how it looks on Steam, when it sleeps. */}
                <div className="mt-1.5 flex flex-wrap items-center gap-1.5">
                  <Pill icon={<Gamepad2 />} title={`App ${account.appId}`}>
                    {account.gameName ?? `App ${account.appId}`}
                    {account.extraAppIds.length > 0 && (
                      <span className="text-muted-foreground">
                        +{account.extraAppIds.length}
                      </span>
                    )}
                  </Pill>
                  <PersonaPill state={account.personaState} />
                  <TokenPill account={account} />
                  <HealthPills health={account.health} />
                  {isDemoAccount(account.username) && (
                    <Pill tone="warning" title="Local demo data — not a real Steam account">
                      Demo
                    </Pill>
                  )}
                  {account.profile !== "Custom" ? (
                    <Pill tone="muted" icon={<Moon />}>
                      {account.profile}
                    </Pill>
                  ) : (
                    account.humanizeHours > 0 && (
                      <Pill tone="muted" icon={<Moon />}>
                        {account.humanizeHours} h breaks/day
                      </Pill>
                    )
                  )}
                </div>
              </div>
              <div className="flex w-full items-center gap-2 lg:w-auto">
                <Button
                  size="icon"
                  variant="ghost"
                  aria-label="Pick games"
                  title="Pick games from the catalog"
                  onClick={() => setCatalogOpen(true)}
                >
                  <Gamepad2 />
                </Button>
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
                {running &&
                  (account.manuallyPaused ? (
                    <Button
                      className="flex-1 xs:flex-none"
                      onClick={() => void run(() => resumeAccount(account.username))}
                    >
                      <Play /> Resume
                    </Button>
                  ) : (
                    <Button
                      variant="secondary"
                      className="flex-1 xs:flex-none"
                      title="Lets you launch the real game without disconnecting"
                      onClick={() => void run(() => pauseAccount(account.username))}
                    >
                      <Pause /> Pause
                    </Button>
                  ))}
                {running ? (
                  <Button
                    variant="secondary"
                    className="flex-1 xs:flex-none"
                    onClick={() => void run(() => stopAccount(account.username))}
                  >
                    <Square /> Stop
                  </Button>
                ) : (
                  <Button
                    className="flex-1 xs:flex-none"
                    onClick={() => void run(() => startAccount(account.username))}
                  >
                    <Play /> Start
                  </Button>
                )}
              </div>
            </div>

            {editTarget && (
              <AccountForm
                editing={editTarget}
                onSaved={() => setEditTarget(null)}
                onCancelEdit={() => setEditTarget(null)}
              />
            )}

            {catalogOpen && (
              <GameCatalog
                username={account.username}
                appId={account.appId}
                gameName={account.gameName}
                extraAppIds={account.extraAppIds}
                onClose={() => setCatalogOpen(false)}
                onSaved={() => setCatalogOpen(false)}
              />
            )}

            {account.lastError && (
              <p className="rounded-md border border-destructive/40 bg-destructive/10 px-4 py-2 text-sm text-destructive">
                {account.lastError}
              </p>
            )}

            {(account.tokenState === "expired" ||
              account.tokenState === "expiring" ||
              (account.tokenState === "missing" && !account.hasPassword)) && (
              <p className="rounded-md border border-warning/40 bg-warning/10 px-4 py-2 text-sm text-warning">
                {account.tokenState === "expired"
                  ? "The stored refresh token has expired — this account can't log on until it re-authenticates. "
                  : account.tokenState === "missing"
                    ? "No refresh token and no password stored. "
                    : `The refresh token expires ${
                        account.tokenExpiresAt
                          ? new Date(account.tokenExpiresAt * 1000).toLocaleDateString()
                          : "soon"
                      }. `}
                {tokenHint(account)}
              </p>
            )}

            <Tabs
              items={[
                { value: "overview", label: "Overview" },
                {
                  value: "achievements",
                  label: "Achievements",
                  hint: account.achievements
                    ? `${account.achievements.unlocked}/${account.achievements.total}`
                    : undefined,
                },
                {
                  value: "games",
                  label: "Games",
                  hint: String(1 + account.extraAppIds.length),
                },
                { value: "session", label: "Session" },
              ]}
              value={tab}
              onChange={setTab}
            />

            {tab === "overview" && (
              <div className="space-y-6">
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
                      emulatedShare === null
                        ? "—"
                        : `${emulatedShare.toFixed(0)} %`
                    }
                    hint="Part of the Steam total added by Presence"
                  />
                </div>

                <TrendChart
                  data={account.daily}
                  title="This account — last 14 days"
                />
              </div>
            )}

            {tab === "achievements" && (
              <Achievements
                key={account.appId}
                username={account.username}
                appId={account.appId}
                progress={account.achievements}
                pinnedApiName={account.pinnedAchievement}
                onError={setError}
              />
            )}

            {tab === "games" && (
              <div className="space-y-6">
                <GameGoals
                  key={`${account.appId}-${account.extraAppIds.join(",")}`}
                  account={account}
                  onError={setError}
                />

                <FreeLicenses account={account} onError={setError} />

                <CardFarming
                  key={String(account.farmCards)}
                  account={account}
                  onError={setError}
                />

                {account.emulatedByGame.length === 0 ? (
                  <Card className="rise-in">
                    <CardContent className="p-5 text-xs text-muted-foreground">
                      Nothing emulated yet — time shows up here once the account
                      has run.
                    </CardContent>
                  </Card>
                ) : (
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

                <Button variant="secondary" onClick={() => setCatalogOpen(true)}>
                  <Gamepad2 /> Pick games
                </Button>
              </div>
            )}

            {tab === "session" && (
              <div className="space-y-6">
                <ProfileControl
                  key={`${account.username}-${account.profile}`}
                  username={account.username}
                  initial={account.profile}
                  onError={setError}
                />

                <div className="grid grid-cols-2 gap-4 sm:grid-cols-4">
                  <StatTile
                    label="Connections"
                    value={String(account.counters.connects)}
                  />
                  <StatTile
                    label="Logins"
                    value={String(account.counters.auths)}
                  />
                  <StatTile
                    label="Disconnects"
                    value={String(account.counters.disconnects)}
                  />
                  <StatTile
                    label="Session conflicts"
                    value={String(account.counters.sessionConflicts)}
                  />
                </div>
              </div>
            )}
          </>
        )}
      </main>
    </div>
  );
}
