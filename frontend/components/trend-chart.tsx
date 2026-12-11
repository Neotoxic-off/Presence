"use client";

import { useId, useState } from "react";

import { formatHours } from "@/lib/format";
import { areaPath, smoothPath } from "@/lib/trend-path";
import { Card, CardContent } from "@/components/ui/card";

interface TrendChartProps {
  data: { date: string; minutes: number }[];
  title?: string;
}

const WIDTH = 720;
const HEIGHT = 160;
const PAD = 8;

function dayLabel(iso: string): string {
  if (!iso) return "";
  const date = new Date(`${iso}T00:00:00`);
  return date.toLocaleDateString(undefined, { day: "numeric", month: "short" });
}

/** Smooth area+line curve of emulated hours per day, with a hover crosshair. */
export function TrendChart({
  data,
  title = "Emulated trend — last 14 days",
}: TrendChartProps): React.JSX.Element {
  const gradientId = useId();
  const [hover, setHover] = useState<number | null>(null);

  const max = Math.max(...data.map((point) => point.minutes), 1);
  const stepX = data.length > 1 ? (WIDTH - PAD * 2) / (data.length - 1) : 0;

  const points = data.map((point, index) => ({
    x: PAD + index * stepX,
    y: HEIGHT - PAD - (point.minutes / max) * (HEIGHT - PAD * 2),
    ...point,
  }));

  const line = smoothPath(points);
  const area = areaPath(points, HEIGHT - PAD);

  const active = hover !== null ? (points[hover] ?? null) : null;
  const total = data.reduce((sum, point) => sum + point.minutes, 0);
  const avg = data.length ? total / data.length : 0;

  return (
    <Card className="rise-in">
      <CardContent className="p-4 sm:p-5">
        <div className="flex flex-wrap items-baseline justify-between gap-2">
          <p className="text-[11px] font-medium uppercase tracking-[0.2em] text-muted-foreground">
            {title}
          </p>
          <p className="text-xs text-muted-foreground">
            {active ? (
              <>
                <span className="text-foreground">{dayLabel(active.date)}</span> ·{" "}
                {formatHours(active.minutes)}
              </>
            ) : (
              <>
                {formatHours(total)} total · {formatHours(avg)}/day avg
              </>
            )}
          </p>
        </div>

        <div className="mt-3 flex gap-2">
          {/* Y-axis labels, aligned to the gridlines (PAD-inset top/bottom). */}
          <div className="flex h-32 w-9 shrink-0 flex-col justify-between py-[7px] text-right text-[10px] tabular-nums text-muted-foreground/70 sm:h-40 sm:w-12">
            <span>{formatHours(max)}</span>
            <span>{formatHours(max / 2)}</span>
            <span>0</span>
          </div>

          <div className="min-w-0 flex-1">
            <svg
              viewBox={`0 0 ${WIDTH} ${HEIGHT}`}
              className="block h-32 w-full sm:h-40"
              preserveAspectRatio="none"
              onMouseLeave={() => {
                setHover(null);
              }}
            >
              <defs>
                <linearGradient id={gradientId} x1="0" y1="0" x2="0" y2="1">
                  <stop offset="0%" stopColor="var(--primary)" stopOpacity="0.35" />
                  <stop offset="100%" stopColor="var(--primary)" stopOpacity="0" />
                </linearGradient>
              </defs>

              {[PAD, HEIGHT / 2, HEIGHT - PAD].map((y) => (
                <line
                  key={y}
                  x1={PAD}
                  y1={y}
                  x2={WIDTH - PAD}
                  y2={y}
                  stroke="var(--border)"
                  strokeOpacity="0.4"
                  strokeWidth="1"
                  vectorEffect="non-scaling-stroke"
                />
              ))}

              {area && <path d={area} fill={`url(#${gradientId})`} />}
              {line && (
                <path
                  d={line}
                  fill="none"
                  stroke="var(--primary)"
                  strokeWidth="2"
                  strokeLinecap="round"
                  vectorEffect="non-scaling-stroke"
                />
              )}

              {active && (
                <>
                  <line
                    x1={active.x}
                    y1={PAD}
                    x2={active.x}
                    y2={HEIGHT - PAD}
                    stroke="var(--border)"
                    strokeWidth="1"
                    vectorEffect="non-scaling-stroke"
                  />
                  <circle cx={active.x} cy={active.y} r="4" fill="var(--primary)" />
                </>
              )}

              {points.map((point, index) => (
                <rect
                  key={point.date}
                  x={point.x - stepX / 2}
                  y={0}
                  width={stepX || WIDTH}
                  height={HEIGHT}
                  fill="transparent"
                  onMouseEnter={() => {
                    setHover(index);
                  }}
                />
              ))}
            </svg>
          </div>
        </div>

        <div className="ml-11 mt-1 flex justify-between text-[10px] text-muted-foreground sm:ml-14">
          <span>{dayLabel(data[0]?.date ?? "")}</span>
          <span>{dayLabel(data[data.length - 1]?.date ?? "")}</span>
        </div>
      </CardContent>
    </Card>
  );
}
