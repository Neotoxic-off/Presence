"use client";

import Link from "next/link";
import { Target } from "lucide-react";

import type { Account } from "@/lib/api";
import { formatHours } from "@/lib/format";
import { cn } from "@/lib/utils";
import { MOTION_SLOW_MS, useEntrance } from "@/lib/use-entrance";
import { GameCapsule } from "@/components/game-capsule";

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
  const entering = useEntrance(MOTION_SLOW_MS);
  const percent = Math.min(100, (row.minutes / (row.goalHours * 60)) * 100);

  return (
    <li className="flex items-center gap-3 border-b border-divider px-3 py-2 last:border-b-0">
      <GameCapsule appId={row.appId} className="h-[45px] w-[120px]" />
      <div className="min-w-0 flex-1">
        <div className="flex flex-wrap items-baseline justify-between gap-x-3">
          <p className="min-w-0 truncate">
            {row.gameName}
            <Link
              href={`/accounts/${encodeURIComponent(row.username)}`}
              className="ml-2 text-[13px] text-muted-foreground hover:text-foreground hover:underline"
            >
              {row.personaName ?? row.username}
            </Link>
          </p>
          <p className="shrink-0 text-[13px] text-muted-foreground tabular-nums">
            {formatHours(row.minutes)} / {row.goalHours} h
          </p>
        </div>
        <div className="mt-1 h-1 rounded-sm bg-secondary">
          <div
            className={cn(
              "h-1 rounded-sm",
              entering && "animate-fill",
              percent >= 100 ? "bg-foreground" : "bg-meter",
            )}
            style={{ width: `${Math.max(2, percent)}%` }}
          />
        </div>
      </div>
    </li>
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
    <section aria-labelledby="goals-heading" className="flex flex-col gap-2.5">
      <h2 id="goals-heading" className="shelf-title flex items-center gap-2">
        <Target className="size-4 shrink-0" aria-hidden />
        Hour goals
        <span className="font-normal text-muted-foreground tabular-nums">{rows.length}</span>
      </h2>
      <ul className="rounded-lg border border-border bg-card">
        {rows.map((row) => (
          <GoalLine key={row.key} row={row} />
        ))}
      </ul>
    </section>
  );
}
