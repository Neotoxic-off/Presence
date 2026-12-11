"use client";

import { useEffect, useState } from "react";
import { useParams } from "next/navigation";
import { Gamepad2, Moon, Pause, Pencil, Play, Square, TriangleAlert } from "lucide-react";

import {
  isBehaviorProfile,
  pauseAccount,
  resumeAccount,
  startAccount,
  stopAccount,
  updateAccount,
  type Account,
  type BehaviorProfile,
} from "@/lib/api";
import { subscribeToAccounts } from "@/lib/accounts-stream";
import { goalPercent } from "@/lib/account-summary";
import { isDemoAccount } from "@/lib/demo";
import { formatHours } from "@/lib/format";
import { cn } from "@/lib/utils";
import { AccountForm } from "@/components/account-form";
import { Achievements } from "@/components/achievements";
import { GameCatalog } from "@/components/game-catalog";
import { GameGoals } from "@/components/game-goals";
import { FreeLicenses } from "@/components/free-licenses";
import { CardFarming } from "@/components/card-farming";
import { ErrorBanner } from "@/components/error-banner";
import { TokenPill, tokenHint } from "@/components/token-pill";
import { HealthPills } from "@/components/health-pills";
import { GameCapsule } from "@/components/game-capsule";
import { PlayerAvatar } from "@/components/player-avatar";
import { PAGE_CONTAINER, SiteHeader } from "@/components/site-header";
import { StatusLabel, statusDotClass } from "@/components/status-label";
import { TrendChart } from "@/components/trend-chart";
import { Button } from "@/components/ui/button";
import { Pill } from "@/components/ui/pill";
import { Tabs, tabPanelProps } from "@/components/ui/tabs";
import { PersonaPill } from "@/components/persona-pill";

type Tab = "overview" | "achievements" | "games" | "session";

const TABS_ID = "account-sections";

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
}): React.JSX.Element {
  const [value, setValue] = useState<BehaviorProfile>(initial);
  const [saving, setSaving] = useState(false);
  const dirty = value !== initial;

  async function save(): Promise<void> {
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
    <section aria-labelledby="schedule-heading" className="rounded-lg border border-border bg-card">
      <h2
        id="schedule-heading"
        className="border-b border-divider px-3.5 py-2.5 text-sm font-semibold"
      >
        Play schedule
      </h2>
      <div className="flex flex-wrap items-center justify-between gap-3 px-3.5 py-3">
        <p className="text-[13px] text-muted-foreground">{PROFILE_HINTS[value]}</p>
        <div className="flex w-full items-center gap-2 sm:w-auto">
          <select
            value={value}
            onChange={(event) => {
              const next = event.target.value;
              if (isBehaviorProfile(next)) setValue(next);
            }}
            aria-label="Behavior profile"
            className="flex h-8 w-full min-w-0 flex-1 rounded-md border border-input bg-background px-3 text-sm text-foreground transition-colors hover:border-meter sm:w-44 sm:flex-none"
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
      </div>
    </section>
  );
}

interface Stat {
  label: string;
  value: string;
  hint?: string;
}

/** One bordered strip of numbers, cells split by dividers. */
function StatStrip({ stats, className }: { stats: Stat[]; className: string }): React.JSX.Element {
  return (
    <dl
      className={cn(
        "grid gap-px overflow-hidden rounded-lg border border-border bg-divider",
        className,
      )}
    >
      {stats.map((stat) => (
        <div key={stat.label} className="flex flex-col gap-1 bg-card p-4">
          <dt className="text-[13px] text-muted-foreground">{stat.label}</dt>
          <dd className="text-2xl font-semibold tabular-nums">{stat.value}</dd>
          {stat.hint && <dd className="text-[13px] text-muted-foreground">{stat.hint}</dd>}
        </div>
      ))}
    </dl>
  );
}

function EmulatedPerGame({ account }: { account: Account }): React.JSX.Element {
  if (account.emulatedByGame.length === 0) {
    return (
      <p className="rounded-lg border border-border bg-card px-3.5 py-3 text-[13px] text-muted-foreground">
        Nothing emulated yet — time shows up here once the account has run.
      </p>
    );
  }

  const maxMinutes = Math.max(account.emulatedByGame[0]?.minutes ?? 0, 1);

  return (
    <section aria-labelledby="per-game-heading" className="flex flex-col gap-2.5">
      <h2 id="per-game-heading" className="text-base font-semibold">
        Emulated per game
      </h2>
      <ul className="rounded-lg border border-border bg-card">
        {account.emulatedByGame.map((game) => (
          <li
            key={game.appId}
            className="flex items-center gap-3 border-b border-divider px-3 py-2 last:border-b-0"
          >
            <GameCapsule appId={game.appId} className="h-[27px] w-[72px]" />
            <div className="min-w-0 flex-1">
              <div className="flex items-baseline justify-between gap-3">
                <p className="truncate">{game.name ?? `App ${game.appId}`}</p>
                <p className="text-[13px] text-muted-foreground tabular-nums">
                  {formatHours(game.minutes)}
                </p>
              </div>
              <div className="mt-1 h-1 rounded-sm bg-secondary">
                <div
                  className="h-1 rounded-sm bg-meter"
                  style={{
                    width: `${Math.max(2, (game.minutes / maxMinutes) * 100)}%`,
                  }}
                />
              </div>
            </div>
          </li>
        ))}
      </ul>
    </section>
  );
}

function TokenWarning({ account }: { account: Account }): React.JSX.Element | null {
  const warn =
    account.tokenState === "expired" ||
    account.tokenState === "expiring" ||
    (account.tokenState === "missing" && !account.hasPassword);
  if (!warn) {
    return null;
  }

  return (
    <p className="flex items-start gap-2 rounded-lg border border-border bg-card px-3.5 py-2.5 text-[13px]">
      <TriangleAlert className="mt-px size-3.5 shrink-0" aria-hidden />
      <span>
        <span className="font-semibold">
          {account.tokenState === "expired"
            ? "The stored refresh token has expired — this account can't log on until it re-authenticates. "
            : account.tokenState === "missing"
              ? "No refresh token and no password stored. "
              : `The refresh token expires ${
                  account.tokenExpiresAt
                    ? new Date(account.tokenExpiresAt * 1000).toLocaleDateString()
                    : "soon"
                }. `}
        </span>
        <span className="text-muted-foreground">{tokenHint(account)}</span>
      </span>
    </p>
  );
}

export default function AccountDashboard(): React.JSX.Element {
  const params = useParams<{ username: string }>();
  const username = decodeURIComponent(params.username);

  const [account, setAccount] = useState<Account | null>(null);
  const [error, setError] = useState<string | null>(null);
  // Frozen copy while editing, so live SSE pushes don't reset the form fields.
  const [editTarget, setEditTarget] = useState<Account | null>(null);
  const [catalogOpen, setCatalogOpen] = useState(false);
  const [tab, setTab] = useState<Tab>("overview");

  useEffect(
    () =>
      // The pushed list already carries the client-side demo account when it is on.
      subscribeToAccounts({
        onAccounts: (accounts: Account[]): void => {
          setAccount(
            accounts.find(
              (candidate) => candidate.username.toLowerCase() === username.toLowerCase(),
            ) ?? null,
          );
          setError(null);
        },
        onError: setError,
      }),
    [username],
  );

  async function run(action: () => Promise<void>): Promise<void> {
    try {
      await action();
    } catch (err) {
      setError(err instanceof Error ? err.message : "Request failed");
    }
  }

  const running = account !== null && account.status !== "Stopped" && account.status !== "Error";

  const steamMinutes = account?.steamPlaytimeMinutes ?? null;
  const emulatedShare =
    account && steamMinutes !== null && steamMinutes > 0
      ? Math.min(100, (account.emulatedMinutes / steamMinutes) * 100)
      : null;
  const goal = account ? goalPercent(account) : null;

  return (
    <div className="min-h-dvh">
      <SiteHeader crumb={account?.personaName ?? username} />

      <main className={`${PAGE_CONTAINER} flex flex-col gap-5 pt-7 pb-14`}>
        <ErrorBanner message={error} />

        {account === null ? (
          <p className="text-sm text-muted-foreground">{error ? "" : `Loading '${username}'…`}</p>
        ) : (
          <>
            {/* Phone: avatar and name, then the capsule, then the actions.
                From lg up the blocks sit on one row. */}
            <div className="flex flex-wrap items-center gap-x-5 gap-y-4">
              <div className="flex min-w-0 basis-full items-center gap-4 lg:flex-1 lg:basis-0">
                <span className="relative shrink-0">
                  <PlayerAvatar
                    username={account.username}
                    name={account.personaName}
                    className="size-14 text-lg"
                  />
                  <span
                    className={cn(
                      "absolute -right-0.5 -bottom-0.5 size-3.5 rounded-full ring-2 ring-background",
                      statusDotClass(account.status),
                    )}
                    aria-hidden
                  />
                </span>
                <div className="min-w-0">
                  <h1 className="truncate text-[28px] leading-[1.15] font-semibold tracking-[-0.02em]">
                    {account.personaName ?? account.username}
                  </h1>
                  <p className="truncate font-mono text-xs text-muted-foreground">
                    {account.username}
                  </p>
                </div>
              </div>
              <GameCapsule
                key={account.appId}
                appId={account.appId}
                className="h-[69px] w-[184px] shrink-0"
              />
              <div className="flex w-full items-center gap-2 sm:w-auto">
                <Button
                  size="icon"
                  variant="outline"
                  aria-label="Pick games"
                  title="Pick games from the catalog"
                  onClick={() => {
                    setCatalogOpen(true);
                  }}
                >
                  <Gamepad2 />
                </Button>
                <Button
                  size="icon"
                  variant="outline"
                  aria-label="Edit account"
                  title="Edit account"
                  onClick={() => {
                    setEditTarget((current) => (current ? null : account));
                  }}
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
                      variant="outline"
                      className="flex-1 xs:flex-none"
                      title="Lets you launch the real game without disconnecting"
                      onClick={() => void run(() => pauseAccount(account.username))}
                    >
                      <Pause /> Pause
                    </Button>
                  ))}
                {running ? (
                  <Button
                    variant="outline"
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

            {/* One item per fact, and only facts the numbers below don't already
                repeat: what it plays, how it looks on Steam, when it sleeps. */}
            <div className="-mt-1 flex flex-wrap items-center gap-x-4 gap-y-1.5">
              <StatusLabel status={account.status} />
              <Pill icon={<Gamepad2 />} title={`App ${account.appId}`}>
                {account.gameName ?? `App ${account.appId}`}
                {account.extraAppIds.length > 0 && (
                  <span className="text-muted-foreground">+{account.extraAppIds.length}</span>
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
                  {account.profile} schedule
                </Pill>
              ) : (
                account.humanizeHours > 0 && (
                  <Pill tone="muted" icon={<Moon />}>
                    {account.humanizeHours} h breaks/day
                  </Pill>
                )
              )}
            </div>

            {editTarget && (
              <AccountForm
                editing={editTarget}
                onSaved={() => {
                  setEditTarget(null);
                }}
                onCancelEdit={() => {
                  setEditTarget(null);
                }}
              />
            )}

            {catalogOpen && (
              <GameCatalog
                username={account.username}
                appId={account.appId}
                gameName={account.gameName}
                extraAppIds={account.extraAppIds}
                onClose={() => {
                  setCatalogOpen(false);
                }}
                onSaved={() => {
                  setCatalogOpen(false);
                }}
              />
            )}

            <ErrorBanner message={account.lastError} />
            <TokenWarning account={account} />

            <Tabs
              idPrefix={TABS_ID}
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
              <div {...tabPanelProps(TABS_ID, "overview")} className="flex flex-col gap-6">
                <StatStrip
                  className="grid-cols-1 sm:grid-cols-3"
                  stats={[
                    {
                      label: "Emulated by Presence",
                      value: formatHours(account.emulatedMinutes),
                      hint:
                        goal === null
                          ? "Time announced in-game by this app"
                          : `${goal.toFixed(0)} % of the ${account.goalHours} h goal`,
                    },
                    {
                      label: "Total on Steam",
                      value: steamMinutes === null ? "—" : formatHours(steamMinutes),
                      hint:
                        steamMinutes === null
                          ? "Available once the account is connected"
                          : "Steam playtime for this game, all sources",
                    },
                    {
                      label: "Emulated share",
                      value: emulatedShare === null ? "—" : `${emulatedShare.toFixed(0)} %`,
                      hint: "Part of the Steam total added by Presence",
                    },
                  ]}
                />

                <TrendChart data={account.daily} title="This account — last 14 days" />
              </div>
            )}

            {tab === "achievements" && (
              <div {...tabPanelProps(TABS_ID, "achievements")}>
                <Achievements
                  key={account.appId}
                  username={account.username}
                  appId={account.appId}
                  progress={account.achievements}
                  pinnedApiName={account.pinnedAchievement}
                  onError={setError}
                />
              </div>
            )}

            {tab === "games" && (
              <div {...tabPanelProps(TABS_ID, "games")} className="flex flex-col gap-6">
                <GameGoals
                  key={`${account.appId}-${account.extraAppIds.join(",")}`}
                  account={account}
                  onError={setError}
                />

                <FreeLicenses account={account} onError={setError} />

                <CardFarming key={String(account.farmCards)} account={account} onError={setError} />

                <EmulatedPerGame account={account} />

                <Button
                  variant="outline"
                  className="self-start"
                  onClick={() => {
                    setCatalogOpen(true);
                  }}
                >
                  <Gamepad2 /> Pick games
                </Button>
              </div>
            )}

            {tab === "session" && (
              <div {...tabPanelProps(TABS_ID, "session")} className="flex flex-col gap-6">
                <ProfileControl
                  key={`${account.username}-${account.profile}`}
                  username={account.username}
                  initial={account.profile}
                  onError={setError}
                />

                <StatStrip
                  className="grid-cols-2 sm:grid-cols-4"
                  stats={[
                    { label: "Connections", value: String(account.counters.connects) },
                    { label: "Logins", value: String(account.counters.auths) },
                    { label: "Disconnects", value: String(account.counters.disconnects) },
                    {
                      label: "Session conflicts",
                      value: String(account.counters.sessionConflicts),
                    },
                  ]}
                />
              </div>
            )}
          </>
        )}
      </main>
    </div>
  );
}
