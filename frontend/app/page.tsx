"use client";

import { CalendarClock, Clock, Radio, Trophy } from "lucide-react";

import { type Account } from "@/lib/api";
import { todayMinutes } from "@/lib/account-summary";
import { formatHours } from "@/lib/format";
import { useAccountsStream } from "@/lib/use-accounts-stream";
import { PAGE_CONTAINER, SiteHeader } from "@/components/site-header";
import { AccountsTable } from "@/components/accounts-table";
import { AttentionCard } from "@/components/attention-card";
import { ErrorBanner } from "@/components/error-banner";
import { FreeGamesCard } from "@/components/free-games-card";
import { GameCapsule } from "@/components/game-capsule";
import { GoalsCard } from "@/components/goals-card";
import { OtherStoresCard } from "@/components/other-stores-card";
import { TrendChart } from "@/components/trend-chart";
import { GameBreakdown } from "@/components/game-breakdown";

/** Two or more sections side by side once each gets 320 px. */
const SECTION_GRID =
  "grid items-start gap-6 [grid-template-columns:repeat(auto-fit,minmax(320px,1fr))]";

interface GameTotal {
  appId: number;
  minutes: number;
  name: string;
}

interface GameTotals {
  games: GameTotal[];
  top: GameTotal | null;
}

interface DailyTotal {
  date: string;
  minutes: number;
}

interface Stats extends GameTotals {
  inGame: number;
  totalEmulated: number;
  todayEmulated: number;
  unlocked: number;
  achievements: number;
  daily: DailyTotal[];
}

/** Emulated minutes per game, all accounts merged, biggest first. */
function collectGames(accounts: Account[]): GameTotals {
  const totals = new Map<number, number>();
  const names = new Map<number, string>();

  accounts.forEach((a) => {
    a.emulatedByGame.forEach((game) => {
      totals.set(game.appId, (totals.get(game.appId) ?? 0) + game.minutes);
      if (game.name) names.set(game.appId, game.name);
    });
  });

  const games = [...totals.entries()]
    .sort((a, b) => b[1] - a[1])
    .map(([appId, minutes]) => ({
      appId,
      minutes,
      name: names.get(appId) ?? `App ${appId}`,
    }));

  return { games, top: games[0] ?? null };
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
  const { games, top } = collectGames(accounts);

  return {
    inGame: accounts.filter((a) => a.status === "InGame").length,
    totalEmulated: accounts.reduce((sum, a) => sum + a.emulatedMinutes, 0),
    todayEmulated: accounts.reduce((sum, a) => sum + todayMinutes(a, now), 0),
    unlocked: accounts.reduce((sum, a) => sum + (a.achievements?.unlocked ?? 0), 0),
    achievements: accounts.reduce((sum, a) => sum + (a.achievements?.total ?? 0), 0),
    daily: collectDaily(accounts),
    games,
    top,
  };
}

interface InlineStat {
  value: string;
  label: string;
  hint: string;
  icon: React.ReactNode;
}

/** Headline numbers across every account, read as one line under the title. */
function summaryStats(stats: Stats, accountCount: number): InlineStat[] {
  return [
    {
      value: formatHours(stats.totalEmulated),
      label: "total emulated",
      hint: "across all accounts",
      icon: <Clock />,
    },
    {
      value: formatHours(stats.todayEmulated),
      label: "today",
      hint: "emulated since midnight",
      icon: <CalendarClock />,
    },
    {
      value: `${stats.inGame} / ${accountCount}`,
      label: "in-game now",
      hint: "accounts live",
      icon: <Radio />,
    },
    {
      value: `${stats.unlocked} / ${stats.achievements}`,
      label: "achievements",
      icon: <Trophy />,
      hint:
        stats.achievements > 0
          ? `${((stats.unlocked / stats.achievements) * 100).toFixed(0)} % unlocked`
          : "on the boosted games",
    },
  ];
}

/** The most emulated game, over its wide library art. */
function TopGame({ game }: { game: GameTotal }): React.JSX.Element {
  return (
    <div className="relative h-28 flex-[1_1_420px] overflow-hidden rounded-lg border border-border bg-card">
      <GameCapsule
        key={game.appId}
        appId={game.appId}
        variant="hero"
        className="absolute top-0 right-0 h-full w-[70%] rounded-none object-cover"
      />
      <span
        aria-hidden
        className="absolute inset-0 bg-[linear-gradient(90deg,var(--card)_34%,color-mix(in_srgb,var(--card)_80%,transparent)_52%,transparent_80%)]"
      />
      <div className="relative flex h-full flex-col justify-center px-[18px]">
        <span className="text-[13px] text-muted-foreground">Top game</span>
        <span className="truncate text-xl font-semibold">{game.name}</span>
        <span className="text-[13px] text-muted-foreground">
          {formatHours(game.minutes)} emulated
        </span>
      </div>
    </div>
  );
}

/** Title, headline numbers and the top game; numbers only once accounts exist. */
function Overview({
  stats,
  accountCount,
}: {
  stats: Stats | null;
  accountCount: number;
}): React.JSX.Element {
  return (
    <div className="flex flex-wrap items-stretch gap-5">
      <div className="flex flex-[1_1_420px] flex-col justify-center">
        <h1 className="text-[28px] leading-[1.15] font-semibold tracking-[-0.02em]">Dashboard</h1>
        {stats && (
          <div className="mt-3 grid grid-cols-2 gap-x-6 gap-y-2.5 text-muted-foreground">
            {summaryStats(stats, accountCount).map((stat) => (
              <p key={stat.label} className="[&_svg]:mr-1.5 [&_svg]:inline [&_svg]:size-3.5">
                <span aria-hidden>{stat.icon}</span>
                <b className="font-semibold text-foreground tabular-nums">{stat.value}</b>{" "}
                {stat.label}
                <span className="block pl-5 text-xs">{stat.hint}</span>
              </p>
            ))}
          </div>
        )}
      </div>
      {stats?.top && <TopGame game={stats.top} />}
    </div>
  );
}

export default function Dashboard(): React.JSX.Element {
  const { accounts, error, setError } = useAccountsStream();
  const hasAccounts = accounts !== null && accounts.length > 0;
  const stats = hasAccounts ? derive(accounts, new Date()) : null;

  return (
    <div className="min-h-dvh">
      <SiteHeader crumb={accounts === null ? undefined : `${accounts.length} accounts`} />

      <main className={`${PAGE_CONTAINER} flex flex-col gap-5 pt-7 pb-14`}>
        <ErrorBanner message={error} />

        <Overview stats={stats} accountCount={accounts?.length ?? 0} />

        {hasAccounts && <AttentionCard accounts={accounts} />}

        <AccountsTable
          accounts={accounts}
          onError={setError}
          readOnly
          emptyHint="No accounts yet. Add one from Manage to get started."
        />

        {hasAccounts && stats && (
          <>
            <div className={SECTION_GRID}>
              <FreeGamesCard accounts={accounts} />
              <OtherStoresCard />
            </div>
            <TrendChart data={stats.daily} />
            <div className={SECTION_GRID}>
              <GoalsCard accounts={accounts} />
              <GameBreakdown games={stats.games} />
            </div>
          </>
        )}
      </main>
    </div>
  );
}
