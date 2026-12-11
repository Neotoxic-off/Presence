"use client";

import Link from "next/link";
import { Target } from "lucide-react";

import type { Account } from "@/lib/api";
import { formatHours } from "@/lib/format";
import { cn } from "@/lib/utils";
import { GameCapsule } from "@/components/game-capsule";
import { Card, CardContent } from "@/components/ui/card";

interface GoalRow {
  key: string;
  username: string;
  personaName: string | null;
  appId: number;
  gameName: string;
  minutes: number;
  goalHours: number;
}

/** One row per game with a goal, closest to done first. */
function collect(accounts: Account[]): GoalRow[] {
  return accounts
    .flatMap((account) =>
      Object.entries(account.goalHoursByApp)
        .filter(([, hours]) => hours > 0)
        .map(([appId, hours]) => {
          const id = Number(appId);
          const game = account.emulatedByGame.find((entry) => entry.appId === id);
          return {
            key: `${account.username}-${appId}`,
            username: account.username,
            personaName: account.personaName,
            appId: id,
            gameName:
              (id === account.appId ? account.gameName : null) ?? game?.name ?? `App ${appId}`,
            minutes: game?.minutes ?? 0,
            goalHours: hours,
          };
        }),
    )
    .sort((a, b) => b.minutes / (b.goalHours * 60) - a.minutes / (a.goalHours * 60));
}

function GoalLine({ row }: { row: GoalRow }): React.JSX.Element {
  const percent = Math.min(100, (row.minutes / (row.goalHours * 60)) * 100);

  return (
    <div className="flex items-center gap-3">
      <GameCapsule appId={row.appId} className="h-8 w-[84px]" />
      <div className="min-w-0 flex-1">
        <div className="flex flex-wrap items-baseline justify-between gap-x-3">
          <p className="min-w-0 truncate text-sm">
            {row.gameName}
            <Link
              href={`/accounts/${encodeURIComponent(row.username)}`}
              className="ml-2 text-xs text-muted-foreground hover:text-primary hover:underline"
            >
              {row.personaName ?? row.username}
            </Link>
          </p>
          <p className="shrink-0 text-xs tabular-nums text-muted-foreground">
            {formatHours(row.minutes)} / {row.goalHours} h
          </p>
        </div>
        <div className="mt-1 h-1 rounded bg-secondary/80">
          <div
            className={cn(
              "h-1 rounded transition-[width] duration-500",
              percent >= 100 ? "bg-success" : "bg-primary/70",
            )}
            style={{ width: `${Math.max(2, percent)}%` }}
          />
        </div>
      </div>
    </div>
  );
}

/**
 * Every hour goal across accounts, so the ones about to finish (and free the
 * account for another game) are visible without opening each profile.
 */
export function GoalsCard({ accounts }: { accounts: Account[] }): React.JSX.Element | null {
  const rows = collect(accounts);

  if (rows.length === 0) {
    return null;
  }

  return (
    <Card className="rise-in">
      <CardContent className="space-y-3 p-4 sm:p-5">
        <p className="flex items-center gap-1.5 text-[11px] font-medium uppercase tracking-[0.2em] text-muted-foreground">
          <Target className="size-3.5" /> Hour goals · {rows.length}
        </p>
        {rows.map((row) => (
          <GoalLine key={row.key} row={row} />
        ))}
      </CardContent>
    </Card>
  );
}
