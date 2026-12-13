"use client";

import { Activity } from "lucide-react";

import type { Account } from "@/lib/api";
import { statusText, tokenCountdown } from "@/lib/account-row";
import { formatRelativeTime } from "@/lib/format";
import { formatUptime, getHealth, timelineBars, type ConnectionState } from "@/lib/insights-plus";
import { cn } from "@/lib/utils";
import { StatStrip } from "@/components/stat-strip";
import { InsightCard, useInsight } from "@/components/steam-insight-card";

const STATE_STYLES: Record<ConnectionState, { label: string; color: string }> = {
  Connected: { label: "Connected", color: "bg-mint" },
  BackingOff: { label: "Backing off", color: "bg-peach" },
  Disconnected: { label: "Disconnected", color: "bg-muted-foreground/60" },
};

function Timeline({ bars }: { bars: ReturnType<typeof timelineBars> }): React.JSX.Element {
  return (
    <figure className="flex flex-col gap-2">
      <figcaption className="text-xs text-muted-foreground">Last 7 days</figcaption>
      <div
        role="img"
        aria-label={bars.length === 0 ? "No samples yet" : "Connection state over the last 7 days"}
        className="relative h-3 overflow-hidden rounded-sm bg-background"
      >
        {bars.map((bar) => (
          <span
            key={bar.key}
            title={STATE_STYLES[bar.state].label}
            className={cn("absolute inset-y-0", STATE_STYLES[bar.state].color)}
            style={{ left: `${bar.left}%`, width: `${bar.width}%` }}
          />
        ))}
      </div>
      <ul className="flex flex-wrap gap-x-4 gap-y-1 text-xs text-muted-foreground">
        {Object.values(STATE_STYLES).map((style) => (
          <li key={style.label} className="flex items-center gap-1.5">
            <span aria-hidden className={cn("size-2 rounded-full", style.color)} />
            {style.label}
          </li>
        ))}
      </ul>
    </figure>
  );
}

function Fact({ label, value }: { label: string; value: string }): React.JSX.Element {
  return (
    <div className="flex items-baseline justify-between gap-3 border-b border-divider py-2 last:border-b-0">
      <dt className="text-[13px] text-muted-foreground">{label}</dt>
      <dd className="min-w-0 truncate text-right text-sm" title={value}>
        {value}
      </dd>
    </div>
  );
}

/** Uptime, reconnects, errors and the 7-day connection timeline of one account. */
export function HealthPanel({ account }: { account: Account }): React.JSX.Element {
  const load = useInsight(account.username, getHealth);
  const now = new Date();
  const when = (iso: string | null): string =>
    iso === null ? "Never" : formatRelativeTime(iso, now);

  return (
    <InsightCard id="health-heading" title="Connection health" icon={<Activity />} load={load}>
      {(health) => (
        <>
          <StatStrip
            className="grid-cols-2 sm:grid-cols-4"
            stats={[
              { label: "Uptime, 7 days", value: formatUptime(health.uptimePercent) },
              { label: "Reconnects, 7 days", value: String(health.reconnects) },
              { label: "Disconnects", value: String(health.disconnects) },
              { label: "Session conflicts", value: String(health.sessionConflicts) },
            ]}
          />
          <Timeline bars={timelineBars(health.segments, health.windowStart, now.getTime())} />
          <dl>
            <Fact label="Status" value={statusText(account.status)} />
            <Fact label="Last error" value={health.lastError ?? "None"} />
            <Fact
              label="Token"
              value={tokenCountdown(account.tokenState, account.tokenExpiresAt, now.getTime())}
            />
            <Fact label="Last claim" value={when(health.lastClaimAt)} />
            <Fact label="Last insight read" value={when(health.lastInsightReadAt)} />
          </dl>
        </>
      )}
    </InsightCard>
  );
}
