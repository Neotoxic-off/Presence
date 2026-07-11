"use client";

import { CalendarClock, Clock, Gamepad2, Radio } from "lucide-react";

import { type Account } from "@/lib/api";
import { formatHours } from "@/lib/format";
import { useAccountsStream } from "@/lib/use-accounts-stream";
import { Card, CardContent } from "@/components/ui/card";
import { SiteHeader } from "@/components/site-header";
import { AccountsTable } from "@/components/accounts-table";
import { TrendChart } from "@/components/trend-chart";
import { ActivityLog } from "@/components/activity-log";
import { GameBreakdown } from "@/components/game-breakdown";

function StatTile({
  label,
  icon,
  children,
}: {
  label: string;
  icon: React.ReactNode;
  children: React.ReactNode;
}) {
  return (
    <Card className="rise-in">
      <CardContent className="space-y-1 p-5">
        <div className="flex items-center gap-2 text-muted-foreground">
          <span className="text-primary/80 [&_svg]:size-3.5">{icon}</span>
          <p className="text-[11px] font-medium uppercase tracking-[0.2em]">{label}</p>
        </div>
        {children}
      </CardContent>
    </Card>
  );
}

function derive(accounts: Account[]) {
  const inGame = accounts.filter((a) => a.status === "InGame").length;
  const totalEmulated = accounts.reduce((sum, a) => sum + a.emulatedMinutes, 0);
  const todayEmulated = accounts.reduce(
    (sum, a) => sum + (a.daily[a.daily.length - 1]?.minutes ?? 0),
    0,
  );

  const gameTotals = new Map<number, number>();
  const gameNames = new Map<number, string>();
  accounts.forEach((a) =>
    a.emulatedByGame.forEach((game) => {
      gameTotals.set(game.appId, (gameTotals.get(game.appId) ?? 0) + game.minutes);
      if (game.name) gameNames.set(game.appId, game.name);
    }),
  );
  const topGame = [...gameTotals.entries()].sort((a, b) => b[1] - a[1])[0];
  const topGameName = topGame ? (gameNames.get(topGame[0]) ?? `App ${topGame[0]}`) : null;

  const games = [...gameTotals.entries()].map(([appId, minutes]) => ({
    appId,
    minutes,
    name: gameNames.get(appId) ?? `App ${appId}`,
  }));

  const globalDaily = new Map<string, number>();
  accounts.forEach((a) =>
    a.daily.forEach((day) =>
      globalDaily.set(day.date, (globalDaily.get(day.date) ?? 0) + day.minutes),
    ),
  );
  const dailyEntries = [...globalDaily.entries()].sort((a, b) => a[0].localeCompare(b[0]));

  return { inGame, totalEmulated, todayEmulated, topGame, topGameName, dailyEntries, games };
}

export default function Dashboard() {
  const { accounts, error, setError, tick } = useAccountsStream();

  const stats = accounts && accounts.length > 0 ? derive(accounts) : null;
  const accountCount = accounts?.length ?? 0;

  return (
    <div className="min-h-dvh">
      <SiteHeader />

      <main className="mx-auto max-w-4xl space-y-6 px-6 py-10">
        {error && (
          <p className="rounded-md border border-destructive/40 bg-destructive/10 px-4 py-2 text-sm text-destructive">
            {error}
          </p>
        )}

        {stats && (
          <div className="grid grid-cols-2 gap-4 sm:grid-cols-4">
            <StatTile label="Total emulated" icon={<Clock />}>
              <p className="text-2xl font-bold tabular-nums">
                {formatHours(stats.totalEmulated)}
              </p>
              <p className="text-xs text-muted-foreground">across all accounts</p>
            </StatTile>
            <StatTile label="Today" icon={<CalendarClock />}>
              <p className="text-2xl font-bold tabular-nums">
                {formatHours(stats.todayEmulated)}
              </p>
              <p className="text-xs text-muted-foreground">emulated since midnight</p>
            </StatTile>
            <StatTile label="In-game now" icon={<Radio />}>
              <p className="text-2xl font-bold tabular-nums">
                {stats.inGame}
                <span className="text-sm text-muted-foreground"> / {accountCount}</span>
              </p>
              <p className="text-xs text-muted-foreground">accounts live</p>
            </StatTile>
            <StatTile label="Top game" icon={<Gamepad2 />}>
              <p className="truncate text-2xl font-bold">{stats.topGameName ?? "—"}</p>
              {stats.topGame && (
                <p className="text-xs text-muted-foreground">
                  {formatHours(stats.topGame[1])} emulated
                  {stats.topGameName?.startsWith("App ") ? "" : ` · App ${stats.topGame[0]}`}
                </p>
              )}
            </StatTile>
            <TrendChart
              data={stats.dailyEntries.map(([date, minutes]) => ({ date, minutes }))}
            />
            <GameBreakdown games={stats.games} />
          </div>
        )}

        <AccountsTable
          accounts={accounts}
          onError={setError}
          readOnly
          emptyHint="No accounts yet. Add one from Manage to get started."
        />

        <ActivityLog refreshKey={tick} />
      </main>
    </div>
  );
}
