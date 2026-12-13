"use client";

import { startTransition, useEffect, useState, ViewTransition } from "react";
import { useParams, useSearchParams } from "next/navigation";
import { Gamepad2, Moon, Pause, Play, QrCode, Settings, Square, TriangleAlert } from "lucide-react";

import { isBehaviorProfile, updateAccount, type Account, type BehaviorProfile } from "@/lib/api";
import { subscribeToAccounts } from "@/lib/accounts-stream";
import { sectionFromQuery, type AccountSection } from "@/lib/account-sections";
import { goalPercent } from "@/lib/account-summary";
import { profileOptionLabel } from "@/lib/account-tools";
import { formatHours } from "@/lib/format";
import { toast } from "@/lib/toast";
import { MOTION_SLOW_MS, useEntrance } from "@/lib/use-entrance";
import { useAccountControl } from "@/lib/use-account-control";
import { usePending } from "@/lib/use-pending";
import type { PendingCounts } from "@/lib/activity";
import { cn } from "@/lib/utils";
import { accountTransitionName } from "@/lib/view-transition";
import { AccountSettings } from "@/components/account-settings";
import { AccountSidebar, FixBadge, SECTION_META } from "@/components/account-sidebar";
import { LinkDialog } from "@/components/link-dialog";
import { Achievements } from "@/components/achievements";
import { GameCatalog } from "@/components/game-catalog";
import { GameGoals } from "@/components/game-goals";
import { CardFarming } from "@/components/card-farming";
import { PendingPills } from "@/components/pending-items";
import { ErrorBanner } from "@/components/error-banner";
import { TokenPill, tokenHint } from "@/components/token-pill";
import { HealthPills } from "@/components/health-pills";
import { GameCapsule } from "@/components/game-capsule";
import { PlayerAvatar } from "@/components/player-avatar";
import { PAGE_CONTAINER, SiteHeader } from "@/components/site-header";
import { StatusCaption, StatusLabel, statusRingClass } from "@/components/status-label";
import { TrendChart } from "@/components/trend-chart";
import { Button } from "@/components/ui/button";
import { Pill } from "@/components/ui/pill";
import { Select } from "@/components/ui/select";
import { tabPanelProps } from "@/components/ui/tabs";
import { PersonaPill } from "@/components/persona-pill";
import { ScheduleWeek, useScheduleWeek } from "@/components/schedule-week";
import { StatStrip } from "@/components/stat-strip";
import { HealthPanel } from "@/components/health-panel";
import { ProfileSection } from "@/components/profile-section";
import { SecuritySection } from "@/components/security-section";
import { StoreSection } from "@/components/store-section";
import { TitledSection } from "@/components/titled-section";
import { LibraryCard } from "@/components/library-card";
import { useCan } from "@/components/session-gate";

const TABS_ID = "account-sections";

/** Phones: every control on the page is at least a 44 px tap target; desktop keeps its compact sizes. */
const PHONE_TAP_TARGETS =
  "max-sm:[&_:is(a,button,select,input:not([type=checkbox]),label:has(input))]:min-h-11 max-sm:[&_button]:min-w-11";

const PROFILE_HINTS: Record<BehaviorProfile, string> = {
  Custom: "Downtime driven by the daily breaks set in Settings. 0 = always on.",
  Human: "Sleeps 8 h, works weekdays — plays ~5-8 h on weekdays, more on weekends.",
  Nerd: "Sleeps late and short, meal breaks only — ~15 h per day.",
  Shared: "Several people trading off — ~20 h per day with short gaps.",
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
  const week = useScheduleWeek(username);
  const dirty = value !== initial;

  async function save(): Promise<void> {
    setSaving(true);
    try {
      await updateAccount(username, { profile: value });
      toast("Saved the play schedule.");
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
        className="border-b border-divider px-3.5 py-2.5 text-[17px] font-semibold"
      >
        Play schedule
      </h2>
      <div className="flex flex-wrap items-center justify-between gap-3 px-3.5 py-3">
        <p className="text-[13px] text-muted-foreground">{PROFILE_HINTS[value]}</p>
        <div className="flex w-full items-center gap-2 sm:w-auto">
          <Select
            value={value}
            onChange={(event) => {
              const next = event.target.value;
              if (isBehaviorProfile(next)) setValue(next);
            }}
            aria-label="Behavior profile"
            className="h-8 w-full min-w-0 flex-1 sm:w-56 sm:flex-none"
          >
            <option value="Custom">{profileOptionLabel("Custom", week, "Custom")}</option>
            <option value="Human">{profileOptionLabel("Human", week, "Human")}</option>
            <option value="Nerd">{profileOptionLabel("Nerd", week, "Nerd")}</option>
            <option value="Shared">{profileOptionLabel("Shared account", week, "Shared")}</option>
          </Select>
          <Button size="sm" onClick={() => void save()} disabled={!dirty} pending={saving}>
            Save
          </Button>
        </div>
        <ScheduleWeek days={week} profile={value} />
      </div>
    </section>
  );
}

function EmulatedPerGame({ account }: { account: Account }): React.JSX.Element {
  const entering = useEntrance(MOTION_SLOW_MS);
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
      <h2 id="per-game-heading" className="shelf-title">
        Emulated per game
      </h2>
      <ul className="rounded-lg border border-border bg-card">
        {account.emulatedByGame.map((game) => (
          <li
            key={game.appId}
            className="flex items-center gap-3 border-b border-divider px-3 py-2 last:border-b-0"
          >
            <GameCapsule appId={game.appId} className="h-[45px] w-[120px]" />
            <div className="min-w-0 flex-1">
              <div className="flex items-baseline justify-between gap-3">
                <p className="truncate">{game.name ?? `App ${game.appId}`}</p>
                <p className="text-[13px] text-muted-foreground tabular-nums">
                  {formatHours(game.minutes)}
                </p>
              </div>
              <div className="mt-1 h-1 rounded-sm bg-secondary">
                <div
                  className={cn("h-1 rounded-sm bg-meter", entering && "animate-fill")}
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

function TokenWarning({
  account,
  onRelink,
}: {
  account: Account;
  /** Null for a role that cannot re-link: the warning stays, the button goes. */
  onRelink: (() => void) | null;
}): React.JSX.Element | null {
  if (account.tokenState === "ok") {
    return null;
  }

  return (
    <div className="flex flex-wrap items-center gap-x-3 gap-y-2 rounded-lg border border-border bg-card px-3.5 py-2.5 text-[13px]">
      <TriangleAlert className="size-3.5 shrink-0" aria-hidden />
      <p className="min-w-0 flex-1">
        <span className="font-semibold">
          {account.tokenState === "expired"
            ? "The stored refresh token has expired — this account can't log on until it re-authenticates. "
            : account.tokenState === "missing"
              ? "No refresh token stored — this account can't log on. "
              : `The refresh token expires ${
                  account.tokenExpiresAt
                    ? new Date(account.tokenExpiresAt * 1000).toLocaleDateString()
                    : "soon"
                }. `}
        </span>
        <span className="text-muted-foreground">{tokenHint(account)}</span>
      </p>
      {onRelink && (
        <Button size="sm" variant="outline" onClick={onRelink}>
          <QrCode /> Re-link
        </Button>
      )}
    </div>
  );
}

interface HeroActionsProps {
  account: Account;
  onError: (message: string) => void;
  onPickGames: () => void;
  onSettings: () => void;
}

/** Catalog and settings, then the run-state buttons; Start or Resume is the page's one primary. */
function HeroActions({
  account,
  onError,
  onPickGames,
  onSettings,
}: HeroActionsProps): React.JSX.Element {
  const { pending, control } = useAccountControl(account, onError);
  const running = account.status !== "Stopped" && account.status !== "Error";
  const busy = pending !== null;

  return (
    <div className="flex w-full items-center gap-2 sm:w-auto">
      <Button
        size="icon"
        variant="outline"
        aria-label="Pick games"
        title="Pick games from the catalog"
        onClick={onPickGames}
      >
        <Gamepad2 />
      </Button>
      <Button
        size="icon"
        variant="outline"
        aria-label="Settings"
        title="Settings"
        onClick={onSettings}
      >
        <Settings />
      </Button>
      {running &&
        (account.manuallyPaused ? (
          <Button
            variant="primary"
            className="flex-1 xs:flex-none"
            pending={pending === "resume"}
            disabled={busy}
            onClick={() => {
              control("resume");
            }}
          >
            {pending !== "resume" && <Play />} Resume
          </Button>
        ) : (
          <Button
            variant="outline"
            className="flex-1 xs:flex-none"
            title="Lets you launch the real game without disconnecting"
            pending={pending === "pause"}
            disabled={busy}
            onClick={() => {
              control("pause");
            }}
          >
            {pending !== "pause" && <Pause />} Pause
          </Button>
        ))}
      {running ? (
        <Button
          variant="outline"
          className="flex-1 xs:flex-none"
          pending={pending === "stop"}
          disabled={busy}
          onClick={() => {
            control("stop");
          }}
        >
          {pending !== "stop" && <Square />} Stop
        </Button>
      ) : (
        <Button
          variant="primary"
          className="flex-1 xs:flex-none"
          pending={pending === "start"}
          disabled={busy}
          onClick={() => {
            control("start");
          }}
        >
          {pending !== "start" && <Play />} Start
        </Button>
      )}
    </div>
  );
}

/** Live reads from the breathing dot and the words; every other state from its icon and label. */
function HeroStatus({ account }: { account: Account | null }): React.JSX.Element {
  if (account === null) {
    return <span className="text-[13px] text-muted-foreground">Loading…</span>;
  }
  if (account.status === "InGame") {
    return (
      <span className="flex items-center gap-2 text-[13px]">
        <span aria-hidden className="live-dot" />
        <StatusCaption status={account.status} />
      </span>
    );
  }
  return <StatusLabel status={account.status} className="text-[13px]" />;
}

interface AccountHeroProps {
  /** From the URL: known before the account loads, so the dashboard tile can morph in at once. */
  username: string;
  account: Account | null;
  actions: React.ReactNode;
}

/** Avatar and name over the game's hero banner; the dashboard tile of the account morphs into it. */
function AccountHero({ username, account, actions }: AccountHeroProps): React.JSX.Element {
  return (
    <ViewTransition name={accountTransitionName(username)} share="morph" default="none">
      <div className="relative isolate flex min-h-[116px] flex-wrap items-center gap-x-5 gap-y-4 overflow-hidden rounded-tile bg-card p-4 shadow-surface sm:px-6 sm:py-5">
        {account && (
          <span
            aria-hidden
            className="absolute inset-0 -z-10 brightness-[.8] *:size-full *:rounded-none *:object-cover *:object-center"
          >
            <GameCapsule key={account.appId} appId={account.appId} variant="hero" />
          </span>
        )}
        <span
          aria-hidden
          className="absolute inset-0 -z-10 bg-[linear-gradient(to_top,var(--background),transparent_75%),linear-gradient(to_right,color-mix(in_oklab,var(--background)_70%,transparent),transparent_60%)]"
        />
        <div className="flex min-w-0 basis-full items-center gap-4 lg:flex-1 lg:basis-0">
          <span
            className={cn(
              "grid size-[60px] shrink-0 place-items-center rounded-full p-[3px]",
              account ? statusRingClass(account.status) : "bg-quiet",
            )}
          >
            <PlayerAvatar
              username={username}
              name={account?.personaName ?? null}
              className="size-full border-[3px] border-background text-xl"
            />
          </span>
          <div className="flex min-w-0 flex-col gap-1">
            <h1 className="truncate text-[26px] leading-[1.1] font-extrabold tracking-[-0.02em] sm:text-[30px]">
              {account?.personaName ?? username}
            </h1>
            <div className="flex min-w-0 flex-wrap items-center gap-x-3 gap-y-1">
              <HeroStatus account={account} />
              <span className="truncate font-mono text-xs text-muted-foreground">{username}</span>
            </div>
          </div>
        </div>
        {actions}
      </div>
    </ViewTransition>
  );
}

/** One item per fact the numbers below don't already repeat: what it plays, how it looks on Steam, when it sleeps. */
function AccountFacts({
  account,
  pending,
}: {
  account: Account;
  pending: PendingCounts | undefined;
}): React.JSX.Element {
  return (
    <div className="-mt-1 flex animate-rise flex-wrap items-center gap-x-4 gap-y-1.5 max-sm:gap-y-0">
      <Pill icon={<Gamepad2 />} title={`App ${account.appId}`}>
        {account.gameName ?? `App ${account.appId}`}
        {account.extraAppIds.length > 0 && (
          <span className="text-muted-foreground">+{account.extraAppIds.length}</span>
        )}
      </Pill>
      <PersonaPill state={account.personaState} />
      <TokenPill account={account} />
      <HealthPills health={account.health} />
      <PendingPills counts={pending} />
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
  // `?tab=` deep links, e.g. the Fleet page's to the Health group.
  const [tab, setTab] = useState<AccountSection>(sectionFromQuery(useSearchParams().get("tab")));
  const pending = usePending().get(username.toLowerCase());
  const [relinking, setRelinking] = useState(false);
  const canLink = useCan("linkAccounts");

  useEffect(
    () =>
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

  const steamMinutes = account?.steamPlaytimeMinutes ?? null;
  const emulatedShare =
    account && steamMinutes !== null && steamMinutes > 0
      ? Math.min(100, (account.emulatedMinutes / steamMinutes) * 100)
      : null;
  const goal = account ? goalPercent(account) : null;

  return (
    <div className="min-h-dvh">
      <SiteHeader crumb={account?.personaName ?? username} />

      <main className={`${PAGE_CONTAINER} ${PHONE_TAP_TARGETS} flex flex-col gap-5 pt-7 pb-14`}>
        <ErrorBanner message={error} />

        <AccountHero
          username={username}
          account={account}
          actions={
            account && (
              <HeroActions
                account={account}
                onError={setError}
                onPickGames={() => {
                  setCatalogOpen(true);
                }}
                onSettings={() => {
                  setEditTarget((current) => (current ? null : account));
                }}
              />
            )
          }
        />

        {account && (
          <>
            <AccountFacts account={account} pending={pending} />

            {editTarget && (
              <AccountSettings
                account={editTarget}
                onClose={() => {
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
            <TokenWarning
              account={account}
              onRelink={
                canLink
                  ? (): void => {
                      setRelinking(true);
                    }
                  : null
              }
            />

            {relinking && (
              <LinkDialog
                username={account.username}
                onClose={() => {
                  setRelinking(false);
                }}
                onLinked={() => {
                  setRelinking(false);
                  toast(`Re-linked ${account.username}.`);
                }}
              />
            )}

            <div
              className="grid animate-rise gap-5 min-[900px]:grid-cols-[232px_minmax(0,1fr)] min-[900px]:items-start min-[900px]:gap-8"
              style={{ "--i": 1 }}
            >
              <AccountSidebar
                idPrefix={TABS_ID}
                value={tab}
                onChange={(next) => {
                  // A transition, so the group panels cross-fade (see .group-fade).
                  startTransition(() => {
                    setTab(next);
                  });
                }}
                hints={{
                  games: String(1 + account.extraAppIds.length),
                  achievements: account.achievements
                    ? `${account.achievements.unlocked}/${account.achievements.total}`
                    : undefined,
                }}
                toFix={account.checklistToFix.length}
              />

              <ViewTransition
                key={tab}
                name="account-group"
                share="group-fade"
                enter="group-fade"
                default="none"
              >
                <div {...tabPanelProps(TABS_ID, tab)} className="flex min-w-0 flex-col gap-7">
                  <div className="flex flex-wrap items-center gap-x-3 gap-y-1">
                    <h2 className="text-[28px] leading-tight font-bold tracking-[-0.01em]">
                      {SECTION_META[tab].label}
                    </h2>
                    {tab === "security" && <FixBadge count={account.checklistToFix.length} />}
                    <p className="text-[13px] text-muted-foreground">{SECTION_META[tab].intro}</p>
                  </div>

                  {tab === "overview" && (
                    <>
                      <TitledSection title="Stats">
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
                      </TitledSection>
                      <TrendChart data={account.daily} title="Last 14 days" />
                      <EmulatedPerGame account={account} />
                    </>
                  )}

                  {tab === "games" && (
                    <>
                      <TitledSection title="Announced games and goals">
                        <Button
                          variant="outline"
                          className="self-start"
                          onClick={() => {
                            setCatalogOpen(true);
                          }}
                        >
                          <Gamepad2 /> Pick games
                        </Button>
                        <GameGoals
                          key={`${account.appId}-${account.extraAppIds.join(",")}`}
                          account={account}
                          onError={setError}
                        />
                      </TitledSection>
                      <TitledSection title="Behaviour schedule">
                        <ProfileControl
                          key={`${account.username}-${account.profile}-${String(account.humanizeHours)}`}
                          username={account.username}
                          initial={account.profile}
                          onError={setError}
                        />
                      </TitledSection>
                      <TitledSection title="Card farming">
                        <CardFarming
                          key={String(account.farmCards)}
                          account={account}
                          onError={setError}
                        />
                      </TitledSection>
                      <TitledSection title="Library">
                        <LibraryCard username={account.username} />
                      </TitledSection>
                    </>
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

                  {tab === "store" && <StoreSection account={account} onError={setError} />}

                  {tab === "profile" && (
                    <ProfileSection
                      account={account}
                      onPickGames={() => {
                        setCatalogOpen(true);
                      }}
                    />
                  )}

                  {tab === "security" && (
                    <SecuritySection
                      account={account}
                      onRelink={() => {
                        setRelinking(true);
                      }}
                    />
                  )}

                  {tab === "health" && (
                    <>
                      <TitledSection title="Uptime, 7 days">
                        <HealthPanel account={account} />
                      </TitledSection>
                      <TitledSection title="Connection counters">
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
                      </TitledSection>
                    </>
                  )}
                </div>
              </ViewTransition>
            </div>
          </>
        )}
      </main>
    </div>
  );
}
