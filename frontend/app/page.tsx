"use client";

import { CalendarClock, Clock, Gamepad2, Radio, Trophy } from "lucide-react";

import { type Account } from "@/lib/api";
import { formatHours } from "@/lib/format";
import { cn } from "@/lib/utils";
import { useAccountsStream } from "@/lib/use-accounts-stream";
import { Card, CardContent } from "@/components/ui/card";
import { SiteHeader } from "@/components/site-header";
import { AccountsTable } from "@/components/accounts-table";
import { AttentionCard } from "@/components/attention-card";
import { ErrorBanner } from "@/components/error-banner";
import { FreeGamesCard } from "@/components/free-games-card";
import { GoalsCard } from "@/components/goals-card";
import { OtherStoresCard } from "@/components/other-stores-card";
import { TrendChart } from "@/components/trend-chart";
import { GameBreakdown } from "@/components/game-breakdown";

interface Tile {
  label: string;
  icon: React.ReactNode;
  value: string;
  /** Smaller second half of the number, e.g. the "/ 12" of "8 / 12". */
  suffix?: string;
  hint?: string | undefined;
  className?: string | undefined;
}

function StatTile(tile: Tile): React.JSX.Element {
  const { label, icon, value, suffix, hint, className } = tile;

  return (
    <Card className={cn("rise-in", className)}>
      <CardContent className="space-y-1 p-4 sm:p-5">
        <div className="flex items-center gap-2 text-muted-foreground">
          <span className="shrink-0 text-primary/80 [&_svg]:size-3.5">{icon}</span>
          <p className="min-w-0 text-[11px] font-medium uppercase tracking-[0.2em]">{label}</p>
        </div>
        <p className="truncate text-2xl font-bold tabular-nums" title={value}>
          {value}
          {suffix && <span className="text-sm text-muted-foreground"> {suffix}</span>}
        </p>
        {hint && <p className="text-xs text-muted-foreground">{hint}</p>}
      </CardContent>
    </Card>
  );
}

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

function derive(accounts: Account[]): Stats {
  const { games, top } = collectGames(accounts);

  return {
    inGame: accounts.filter((a) => a.status === "InGame").length,
    totalEmulated: accounts.reduce((sum, a) => sum + a.emulatedMinutes, 0),
    todayEmulated: accounts.reduce(
      (sum, a) => sum + (a.daily[a.daily.length - 1]?.minutes ?? 0),
      0,
    ),
    unlocked: accounts.reduce((sum, a) => sum + (a.achievements?.unlocked ?? 0), 0),
    achievements: accounts.reduce((sum, a) => sum + (a.achievements?.total ?? 0), 0),
    daily: collectDaily(accounts),
    games,
    top,
  };
}

/** Headline numbers across every account, above the per-account table. */
function summaryTiles(stats: Stats, accountCount: number): Tile[] {
  return [
    {
      label: "Total emulated",
      icon: <Clock />,
      value: formatHours(stats.totalEmulated),
      hint: "across all accounts",
    },
    {
      label: "Today",
      icon: <CalendarClock />,
      value: formatHours(stats.todayEmulated),
      hint: "emulated since midnight",
    },
    {
      label: "In-game now",
      icon: <Radio />,
      value: String(stats.inGame),
      suffix: `/ ${accountCount}`,
      hint: "accounts live",
    },
    {
      label: "Achievements",
      icon: <Trophy />,
      value: String(stats.unlocked),
      suffix: `/ ${stats.achievements}`,
      hint:
        stats.achievements > 0
          ? `${((stats.unlocked / stats.achievements) * 100).toFixed(0)} % unlocked`
          : "on the boosted games",
    },
    {
      label: "Top game",
      icon: <Gamepad2 />,
      value: stats.top?.name ?? "—",
      hint: stats.top ? `${formatHours(stats.top.minutes)} emulated` : undefined,
    },
  ];
}

/** Tiles and cards above the account list; nothing to show without accounts. */
function Overview({ accounts }: { accounts: Account[] | null }): React.JSX.Element | null {
  if (!accounts || accounts.length === 0) {
    return null;
  }

  const stats = derive(accounts);
  const tiles = summaryTiles(stats, accounts.length);

  return (
    <div className="space-y-4">
      {/* Two per row on a phone, one row of five once there is width; the odd
          last tile spans instead of leaving a hole. */}
      <div className="grid grid-cols-2 gap-4 lg:grid-cols-5">
        {tiles.map((tile, index) => (
          <StatTile
            key={tile.label}
            {...tile}
            className={
              index === tiles.length - 1 && tiles.length % 2 === 1
                ? "col-span-2 lg:col-span-1"
                : undefined
            }
          />
        ))}
      </div>

      <AttentionCard accounts={accounts} />
      <FreeGamesCard accounts={accounts} />
      <OtherStoresCard />
      <GoalsCard accounts={accounts} />
      <TrendChart data={stats.daily} />
      <GameBreakdown games={stats.games} />
    </div>
  );
}

export default function Dashboard(): React.JSX.Element {
  const { accounts, error, setError } = useAccountsStream();

  return (
    <div className="min-h-dvh">
      <SiteHeader />

      <main className="mx-auto max-w-4xl space-y-4 px-4 py-6 sm:space-y-6 sm:px-6 sm:py-10">
        <ErrorBanner message={error} />

        <Overview accounts={accounts} />

        <AccountsTable
          accounts={accounts}
          onError={setError}
          readOnly
          emptyHint="No accounts yet. Add one from Manage to get started."
        />
      </main>
    </div>
  );
}
