"use client";

import { formatHours } from "@/lib/format";
import { MOTION_SLOW_MS, useEntrance } from "@/lib/use-entrance";
import { cn } from "@/lib/utils";
import { GameCapsule } from "@/components/game-capsule";

export interface GameSlice {
  appId: number;
  name: string;
  minutes: number;
}

const MAX_ROWS = 6;

interface BreakdownRow {
  key: string;
  appId: number | null;
  label: string;
  minutes: number;
}

/** The biggest games, then the rest folded into one "N more" row. */
function rank(games: GameSlice[]): BreakdownRow[] {
  const ranked = [...games].filter((g) => g.minutes > 0).sort((a, b) => b.minutes - a.minutes);
  const rows: BreakdownRow[] = ranked.slice(0, MAX_ROWS).map((game) => ({
    key: String(game.appId),
    appId: game.appId,
    label: game.name,
    minutes: game.minutes,
  }));

  const rest = ranked.slice(MAX_ROWS);
  const restMinutes = rest.reduce((sum, g) => sum + g.minutes, 0);
  if (restMinutes > 0) {
    rows.push({ key: "more", appId: null, label: `${rest.length} more`, minutes: restMinutes });
  }
  return rows;
}

/**
 * Emulated time per game across all accounts, as a ranked list: the game art
 * names each row, so no per-game color is needed.
 */
export function GameBreakdown({ games }: { games: GameSlice[] }): React.JSX.Element | null {
  const entering = useEntrance(MOTION_SLOW_MS);
  const rows = rank(games);
  if (rows.length === 0) return null;

  const total = rows.reduce((sum, row) => sum + row.minutes, 0);
  const largest = Math.max(...rows.map((row) => row.minutes));

  return (
    <section aria-labelledby="breakdown-heading" className="flex flex-col gap-2.5">
      <h2 id="breakdown-heading" className="shelf-title">
        Emulated by game
        <span className="ml-1.5 font-normal tracking-normal text-muted-foreground normal-case">
          {formatHours(total)} total
        </span>
      </h2>
      <ul className="rounded-lg border border-border bg-card">
        {rows.map((row) => (
          <li
            key={row.key}
            className="flex items-center gap-3 border-b border-divider px-3 py-2 last:border-b-0"
          >
            {row.appId === null ? (
              <span className="h-[45px] w-[120px] shrink-0" aria-hidden />
            ) : (
              <GameCapsule appId={row.appId} className="h-[45px] w-[120px]" />
            )}
            <div className="min-w-0 flex-1">
              <div className="flex items-baseline justify-between gap-3">
                <p className="min-w-0 truncate">{row.label}</p>
                <p className="shrink-0 text-[13px] text-muted-foreground tabular-nums">
                  {formatHours(row.minutes)}
                  <span className="ml-1.5">{Math.round((row.minutes / total) * 100)} %</span>
                </p>
              </div>
              <div className="mt-1 h-1 rounded-sm bg-secondary">
                <div
                  className={cn("h-1 rounded-sm bg-meter", entering && "animate-fill")}
                  style={{ width: `${Math.max(2, (row.minutes / largest) * 100)}%` }}
                />
              </div>
            </div>
          </li>
        ))}
      </ul>
    </section>
  );
}
