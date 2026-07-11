"use client";

import { useId, useState } from "react";

import { formatHours } from "@/lib/format";
import { Card, CardContent } from "@/components/ui/card";

interface TrendChartProps {
  data: { date: string; minutes: number }[];
}

const WIDTH = 720;
const HEIGHT = 160;
const PAD = 8;

/** Smooth area+line curve of emulated hours per day, with a hover crosshair. */
export function TrendChart({ data }: TrendChartProps) {
  const gradientId = useId();
  const [hover, setHover] = useState<number | null>(null);

  const max = Math.max(...data.map((point) => point.minutes), 1);
  const stepX = data.length > 1 ? (WIDTH - PAD * 2) / (data.length - 1) : 0;

  const points = data.map((point, index) => ({
    x: PAD + index * stepX,
    y: HEIGHT - PAD - (point.minutes / max) * (HEIGHT - PAD * 2),
    ...point,
  }));

  // Catmull-Rom → cubic Bézier for a smooth curve.
  function curve(): string {
    if (points.length < 2) {
      return points.length ? `M ${points[0].x} ${points[0].y}` : "";
    }
    let path = `M ${points[0].x} ${points[0].y}`;
    for (let i = 0; i < points.length - 1; i++) {
      const p0 = points[i - 1] ?? points[i];
      const p1 = points[i];
      const p2 = points[i + 1];
      const p3 = points[i + 2] ?? p2;
      const c1x = p1.x + (p2.x - p0.x) / 6;
      const c1y = p1.y + (p2.y - p0.y) / 6;
      const c2x = p2.x - (p3.x - p1.x) / 6;
      const c2y = p2.y - (p3.y - p1.y) / 6;
      path += ` C ${c1x} ${c1y}, ${c2x} ${c2y}, ${p2.x} ${p2.y}`;
    }
    return path;
  }

  const line = curve();
  const area = line
    ? `${line} L ${points[points.length - 1].x} ${HEIGHT - PAD} L ${points[0].x} ${HEIGHT - PAD} Z`
    : "";

  const active = hover !== null ? points[hover] : null;

  return (
    <Card className="rise-in col-span-2 sm:col-span-4">
      <CardContent className="p-5">
        <div className="flex items-baseline justify-between">
          <p className="text-[11px] font-medium uppercase tracking-[0.2em] text-muted-foreground">
            Emulated trend — last 14 days
          </p>
          {active && (
            <p className="text-xs text-muted-foreground">
              {active.date.slice(5)} · {formatHours(active.minutes)}
            </p>
          )}
        </div>

        <svg
          viewBox={`0 0 ${WIDTH} ${HEIGHT}`}
          className="mt-3 h-40 w-full"
          preserveAspectRatio="none"
          onMouseLeave={() => setHover(null)}
        >
          <defs>
            <linearGradient id={gradientId} x1="0" y1="0" x2="0" y2="1">
              <stop offset="0%" stopColor="var(--primary)" stopOpacity="0.35" />
              <stop offset="100%" stopColor="var(--primary)" stopOpacity="0" />
            </linearGradient>
          </defs>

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
              onMouseEnter={() => setHover(index)}
            />
          ))}
        </svg>

        <div className="mt-1 flex justify-between text-[10px] text-muted-foreground">
          <span>{data[0]?.date.slice(5)}</span>
          <span>{data[data.length - 1]?.date.slice(5)}</span>
        </div>
      </CardContent>
    </Card>
  );
}
