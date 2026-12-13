"use client";

import { useState } from "react";
import { useRouter } from "next/navigation";

import { type Account } from "@/lib/api";
import { todayMinutes } from "@/lib/account-summary";
import { formatHours } from "@/lib/format";
import { needYouLabel, needsAttention, statusSummary } from "@/lib/dashboard-summary";
import { greeting } from "@/lib/greeting";
import { cn } from "@/lib/utils";
import { useAccountsStream } from "@/lib/use-accounts-stream";
import { PAGE_CONTAINER, SiteHeader } from "@/components/site-header";
import { AccountsTable } from "@/components/accounts-table";
import { AttentionCard } from "@/components/attention-card";
import { NowPlayingShelf } from "@/components/dashboard-shelves";
import { ErrorBanner } from "@/components/error-banner";
import { FreeGamesCard } from "@/components/free-games-card";
import { GoalsCard } from "@/components/goals-card";
import { LinkDialog } from "@/components/link-dialog";
import { TrendChart } from "@/components/trend-chart";
import { GameBreakdown } from "@/components/game-breakdown";
import { can } from "@/lib/users";
import { useCan, useMe } from "@/components/session-gate";
import { VisitorDashboard } from "@/components/visitor-dashboard";

/** Two or more sections side by side once each gets 320 px. */
const SECTION_GRID =
  "grid items-start gap-8 [grid-template-columns:repeat(auto-fit,minmax(320px,1fr))]";

interface GameTotal {
  appId: number;
  minutes: number;
  name: string;
}

interface DailyTotal {
  date: string;
  minutes: number;
}

interface Stats {
  inGame: number;
  totalEmulated: number;
  todayEmulated: number;
  unlocked: number;
  achievements: number;
  daily: DailyTotal[];
  games: GameTotal[];
}

/** Emulated minutes per game, all accounts merged, biggest first. */
function collectGames(accounts: Account[]): GameTotal[] {
  const totals = new Map<number, number>();
  const names = new Map<number, string>();

  accounts.forEach((a) => {
    a.emulatedByGame.forEach((game) => {
      totals.set(game.appId, (totals.get(game.appId) ?? 0) + game.minutes);
      if (game.name) names.set(game.appId, game.name);
    });
  });

  return [...totals.entries()]
    .sort((a, b) => b[1] - a[1])
    .map(([appId, minutes]) => ({
      appId,
      minutes,
      name: names.get(appId) ?? `App ${appId}`,
    }));
}

/** Emulated minutes per day, all accounts merged, oldest first. */
function collectDaily(accounts: Account[]): DailyTotal[] {
  const byDate = new Map<string, number>();

  accounts.forEach((a) => {
    a.daily.forEach((day) => byDate.set(day.date, (byDate.get(day.date) ?? 0) + day.minutes));
  });

  return [...byDate.entries()]
    .sort((a, b) => a[0].localeCompare(b[0]))
    .map(([date, minutes]) => ({ date, minutes }));
}

function derive(accounts: Account[], now: Date): Stats {
  return {
    inGame: accounts.filter((a) => a.status === "InGame").length,
    totalEmulated: accounts.reduce((sum, a) => sum + a.emulatedMinutes, 0),
    todayEmulated: accounts.reduce((sum, a) => sum + todayMinutes(a, now), 0),
    unlocked: accounts.reduce((sum, a) => sum + (a.achievements?.unlocked ?? 0), 0),
    achievements: accounts.reduce((sum, a) => sum + (a.achievements?.total ?? 0), 0),
    daily: collectDaily(accounts),
    games: collectGames(accounts),
  };
}

/** Headline numbers across every account, read as one line under the greeting. */
function summaryLine(stats: Stats): string {
  const parts = [
    `${formatHours(stats.todayEmulated)} emulated today`,
    `${formatHours(stats.totalEmulated)} in total`,
  ];
  if (stats.achievements > 0) {
    const share = ((stats.unlocked / stats.achievements) * 100).toFixed(0);
    parts.push(`${stats.unlocked} / ${stats.achievements} achievements (${share} %)`);
  }
  return parts.join(" · ");
}

/** "3 in-game · 1 needs you": only the in-game number is pink, the call to action links to the list. */
function LiveLine({ inGame, needYou }: { inGame: number; needYou: number }): React.JSX.Element {
  return (
    <>
      <span className="whitespace-nowrap">
        {/* Keyed on the count: it ticks in only when the number really changes. */}
        <span
          key={inGame}
          className={cn("inline-block animate-tick tabular-nums", inGame > 0 && "text-live")}
        >
          {inGame}
        </span>{" "}
        in-game
      </span>
      {needYou > 0 && (
        <>
          {" "}
          {/* The separator wraps with the phrase it introduces, never alone at a line end. */}
          <span className="whitespace-nowrap">
            <span aria-hidden className="text-muted-foreground">
              ·
            </span>{" "}
            <a href="#attention" className="underline-offset-[6px] hover:underline">
              <span key={needYou} className="inline-block animate-tick tabular-nums">
                {needYouLabel(needYou)}
              </span>
            </a>
          </span>
        </>
      )}
    </>
  );
}

/**
 * Greeting plus how many accounts are live and how many need a human.
 * Rendered once the stream has answered, so the local hour never differs
 * between server and browser.
 */
function Headline({
  accounts,
  stats,
}: {
  accounts: Account[];
  stats: Stats | null;
}): React.JSX.Element {
  return (
    <section className="flex flex-col gap-3">
      <h1 className="text-[40px] leading-[1.05] font-extrabold tracking-[-0.02em] text-balance sm:text-[56px]">
        {greeting(new Date())}
        <br />
        {stats === null ? (
          "No accounts yet."
        ) : (
          <LiveLine inGame={stats.inGame} needYou={accounts.filter(needsAttention).length} />
        )}
      </h1>
      {stats && (
        <p className="text-lg text-muted-foreground tabular-nums sm:text-xl">
          {summaryLine(stats)}
        </p>
      )}
      {/* Spoken only when the sentence changes, not on every stream push. */}
      <p aria-live="polite" className="sr-only">
        {statusSummary(accounts.map((account) => account.status))}
      </p>
    </section>
  );
}

/** A visitor gets a read-only view of their own accounts; the others get the full dashboard. */
export default function Dashboard(): React.JSX.Element {
  const me = useMe();
  if (me === null) {
    return (
      <div className="min-h-dvh">
        <SiteHeader accountCount={null} />
        <main className={`${PAGE_CONTAINER} pt-6`}>
          <div aria-hidden className="h-[118px] rounded-tile bg-card motion-safe:animate-pulse" />
        </main>
      </div>
    );
  }
  return can(me.role, "viewFleet") ? <FleetDashboard /> : <VisitorDashboard />;
}

function FleetDashboard(): React.JSX.Element {
  const router = useRouter();
  const canLink = useCan("linkAccounts");
  const { accounts, error } = useAccountsStream();
  // Who the QR dialog signs in: null for a new account, a username to re-link it.
  const [linkTarget, setLinkTarget] = useState<{ username: string | null } | null>(null);
  const hasAccounts = accounts !== null && accounts.length > 0;
  const stats = hasAccounts ? derive(accounts, new Date()) : null;

  return (
    <div className="min-h-dvh">
      <SiteHeader accountCount={accounts?.length ?? null} />

      <main className={`${PAGE_CONTAINER} flex flex-col gap-10 pt-6 pb-16 sm:gap-12`}>
        <ErrorBanner message={error} />

        {accounts === null ? (
          <div aria-hidden className="h-[118px] rounded-tile bg-card motion-safe:animate-pulse" />
        ) : (
          <Headline accounts={accounts} stats={stats} />
        )}

        {hasAccounts && (
          <>
            <AttentionCard
              accounts={accounts}
              onRelink={
                canLink
                  ? (account): void => {
                      setLinkTarget({ username: account.username });
                    }
                  : null
              }
            />
            <NowPlayingShelf accounts={accounts} />
            <FreeGamesCard accounts={accounts} />
          </>
        )}

        <AccountsTable
          accounts={accounts}
          onAdd={
            canLink
              ? (): void => {
                  setLinkTarget({ username: null });
                }
              : undefined
          }
        />

        {hasAccounts && stats && (
          <>
            <TrendChart data={stats.daily} />
            <div className={SECTION_GRID}>
              <GoalsCard accounts={accounts} />
              <GameBreakdown games={stats.games} />
            </div>
          </>
        )}
      </main>

      {linkTarget && (
        <LinkDialog
          username={linkTarget.username}
          onClose={() => {
            setLinkTarget(null);
          }}
          onLinked={(username) => {
            setLinkTarget(null);
            // A new account picks its games next, from its own page; a re-linked one keeps its own.
            if (username && linkTarget.username === null) {
              router.push(`/accounts/${encodeURIComponent(username)}`);
            }
          }}
        />
      )}
    </div>
  );
}
