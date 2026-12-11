"use client";

import { formatHours } from "@/lib/format";
import { Card, CardContent } from "@/components/ui/card";

export interface GameSlice {
  appId: number;
  name: string;
  minutes: number;
}

// On-brand accent hues that stay legible on the dark surface; pink leads.
const COLORS = [
  "oklch(0.82 0.09 350)",
  "oklch(0.72 0.13 300)",
  "oklch(0.70 0.12 260)",
  "oklch(0.74 0.11 200)",
  "oklch(0.78 0.12 160)",
  "oklch(0.80 0.12 95)",
];
const OTHER_COLOR = "oklch(0.55 0.02 320)";

const MAX_SLICES = 6;

export function GameBreakdown({ games }: { games: GameSlice[] }): React.JSX.Element | null {
  const ranked = [...games].filter((g) => g.minutes > 0).sort((a, b) => b.minutes - a.minutes);
  if (ranked.length === 0) return null;

  const head = ranked.slice(0, MAX_SLICES);
  const rest = ranked.slice(MAX_SLICES);
  const restMinutes = rest.reduce((sum, g) => sum + g.minutes, 0);

  const slices = head.map((game, index) => ({
    label: game.name,
    minutes: game.minutes,
    color: COLORS[index] ?? OTHER_COLOR,
  }));
  if (restMinutes > 0) {
    slices.push({
      label: `${rest.length} more`,
      minutes: restMinutes,
      color: OTHER_COLOR,
    });
  }

  const total = slices.reduce((sum, s) => sum + s.minutes, 0);

  return (
    <Card className="rise-in">
      <CardContent className="p-4 sm:p-5">
        <div className="flex items-baseline justify-between">
          <p className="text-[11px] font-medium uppercase tracking-[0.2em] text-muted-foreground">
            Emulated by game
          </p>
          <p className="text-xs text-muted-foreground">{formatHours(total)} total</p>
        </div>

        {/* Segmented bar (2px surface gaps between fills). */}
        <div className="mt-4 flex h-3 gap-[2px] overflow-hidden rounded-full">
          {slices.map((slice) => (
            <div
              key={slice.label}
              title={`${slice.label} — ${formatHours(slice.minutes)}`}
              style={{
                width: `${(slice.minutes / total) * 100}%`,
                backgroundColor: slice.color,
              }}
              className="h-full first:rounded-l-full last:rounded-r-full"
            />
          ))}
        </div>

        {/* Legend */}
        <ul className="mt-4 grid grid-cols-1 gap-x-6 gap-y-2 sm:grid-cols-2">
          {slices.map((slice) => (
            <li key={slice.label} className="flex items-center gap-2.5 text-sm">
              <span
                className="size-2.5 shrink-0 rounded-[3px]"
                style={{ backgroundColor: slice.color }}
                aria-hidden
              />
              <span className="min-w-0 flex-1 truncate">{slice.label}</span>
              <span className="shrink-0 text-xs tabular-nums text-muted-foreground">
                {formatHours(slice.minutes)}
                <span className="ml-1.5 text-muted-foreground/60">
                  {Math.round((slice.minutes / total) * 100)}%
                </span>
              </span>
            </li>
          ))}
        </ul>
      </CardContent>
    </Card>
  );
}
