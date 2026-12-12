import { cn } from "@/lib/utils";

export interface Stat {
  label: string;
  value: string;
  hint?: string;
}

/** One bordered strip of numbers, cells split by dividers. */
export function StatStrip({
  stats,
  className,
}: {
  stats: Stat[];
  className: string;
}): React.JSX.Element {
  return (
    <dl
      className={cn(
        "grid gap-px overflow-hidden rounded-lg border border-border bg-divider",
        className,
      )}
    >
      {stats.map((stat) => (
        <div key={stat.label} className="flex flex-col gap-1 bg-card p-4">
          <dt className="text-[13px] text-muted-foreground">{stat.label}</dt>
          {/* Keyed on the value: it ticks in only when the shown number changes. */}
          <dd key={stat.value} className="animate-tick text-2xl font-semibold tabular-nums">
            {stat.value}
          </dd>
          {stat.hint && (
            <dd className="text-[13px] text-muted-foreground tabular-nums">{stat.hint}</dd>
          )}
        </div>
      ))}
    </dl>
  );
}
