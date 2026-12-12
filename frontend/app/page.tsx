"use client";

import { useState } from "react";
import { useRouter } from "next/navigation";

import { type Account } from "@/lib/api";
import { todayMinutes } from "@/lib/account-summary";
import { formatHours } from "@/lib/format";
import { greeting, inGameHeadline } from "@/lib/greeting";
import { useAccountsStream } from "@/lib/use-accounts-stream";
import { PAGE_CONTAINER, SiteHeader } from "@/components/site-header";
import { AccountsTable } from "@/components/accounts-table";
import { AttentionCard } from "@/components/attention-card";
import { AccountsShelf, NowPlayingShelf } from "@/components/dashboard-shelves";
import { ErrorBanner } from "@/components/error-banner";
import { FreeGamesCard } from "@/components/free-games-card";
import { GoalsCard } from "@/components/goals-card";
import { LinkDialog } from "@/components/link-dialog";
import { OtherStoresCard } from "@/components/other-stores-card";
import { TrendChart } from "@/components/trend-chart";
import { GameBreakdown } from "@/components/game-breakdown";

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

/**
 * Greeting plus how many accounts are live. Rendered once the stream has
 * answered, so the local hour never differs between server and browser.
 */
function Headline({
  stats,
  accountCount,
}: {
  stats: Stats | null;
  accountCount: number;
}): React.JSX.Element {
  return (
    <section className="flex flex-col gap-3">
      <h1 className="text-[40px] leading-[1.05] font-extrabold tracking-[-0.02em] sm:text-[56px]">
        {greeting(new Date())}
        <br />
        <span className="gradient-text">{inGameHeadline(stats?.inGame ?? 0, accountCount)}</span>
      </h1>
      {stats && <p className="text-lg text-muted-foreground sm:text-xl">{summaryLine(stats)}</p>}
    </section>
  );
}

export default function Dashboard(): React.JSX.Element {
  const router = useRouter();
  const { accounts, error } = useAccountsStream();
  const [scanning, setScanning] = useState(false);
  const hasAccounts = accounts !== null && accounts.length > 0;
  const stats = hasAccounts ? derive(accounts, new Date()) : null;

  return (
    <div className="min-h-dvh">
      <SiteHeader crumb={accounts === null ? undefined : `${accounts.length} accounts`} />

      <main className={`${PAGE_CONTAINER} flex flex-col gap-10 pt-6 pb-16 sm:gap-12`}>
        <ErrorBanner message={error} />

        {accounts === null ? (
          <div aria-hidden className="h-[118px] rounded-tile bg-card motion-safe:animate-pulse" />
        ) : (
          <Headline stats={stats} accountCount={accounts.length} />
        )}

        {hasAccounts && <NowPlayingShelf accounts={accounts} />}

        {accounts !== null && (
          <AccountsShelf
            accounts={accounts}
            onScan={() => {
              setScanning(true);
            }}
          />
        )}

        {hasAccounts && (
          <>
            <FreeGamesCard accounts={accounts} />
            <OtherStoresCard />
            <AttentionCard accounts={accounts} />
          </>
        )}

        <AccountsTable accounts={accounts} />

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

      {scanning && (
        <LinkDialog
          username={null}
          onClose={() => {
            setScanning(false);
          }}
          onLinked={(username) => {
            setScanning(false);
            // A new account picks its games next, from its own page.
            if (username) router.push(`/accounts/${encodeURIComponent(username)}`);
          }}
        />
      )}
    </div>
  );
}
