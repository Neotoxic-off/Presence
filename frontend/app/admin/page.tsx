"use client";

import { useEffect, useState } from "react";
import Link from "next/link";
import { ChevronRight } from "lucide-react";

import {
  type AccountMetrics,
  accountsNeedingAction,
  failingWebhooks,
  type FleetReport,
  formatMegabytes,
  getFleetMetrics,
  healthHref,
  type Tone,
  uptimeTone,
  webhookSummary,
} from "@/lib/fleet";
import { formatHours, formatRelativeTime } from "@/lib/format";
import { formatUptime } from "@/lib/insights-plus";
import { integrationHref } from "@/lib/integrations";
import { cn } from "@/lib/utils";
import { PAGE_CONTAINER, SiteHeader } from "@/components/site-header";
import { ErrorBanner } from "@/components/error-banner";
import { StatStrip } from "@/components/stat-strip";
import { StatusLabel } from "@/components/status-label";
import {
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableHeader,
  TableRow,
  TableRowHeader,
} from "@/components/ui/table";

type FleetLoad =
  | { readonly state: "loading" }
  | { readonly state: "ready"; readonly report: FleetReport }
  | { readonly state: "failed"; readonly message: string };

const HEAD = "px-4 py-2.5 text-xs font-medium tracking-wide uppercase";
const TITLE = "text-[40px] leading-[1.05] font-extrabold tracking-[-0.02em] sm:text-[56px]";

/** Mint OK, peach needs action, red failed, muted without data. */
const TONE_BG: Record<Tone, string> = {
  ok: "bg-mint",
  action: "bg-peach",
  failed: "bg-destructive",
  none: "bg-quiet",
};

/** Reads the metrics once on mount: the page is a snapshot, reloading it reads again. */
function useFleetMetrics(): FleetLoad {
  const [load, setLoad] = useState<FleetLoad>({ state: "loading" });

  useEffect(() => {
    let current = true;
    getFleetMetrics().then(
      (report) => {
        if (current) setLoad({ state: "ready", report });
      },
      (error: unknown) => {
        if (current) {
          setLoad({
            state: "failed",
            message: error instanceof Error ? error.message : "Could not read the metrics",
          });
        }
      },
    );
    return (): void => {
      current = false;
    };
  }, []);

  return load;
}

function NeedsAction({ report, nowMs }: { report: FleetReport; nowMs: number }): React.JSX.Element {
  const actions = accountsNeedingAction(report.accounts, nowMs);

  return (
    <section aria-labelledby="fleet-actions" className="flex flex-col gap-2.5">
      <h2 id="fleet-actions" className="shelf-title">
        To fix <span className="text-muted-foreground tabular-nums">{actions.length}</span>
      </h2>
      {actions.length === 0 ? (
        <p className="text-[13px] text-muted-foreground">
          No account is in error, and every token has more than 7 days left.
        </p>
      ) : (
        <ul className="max-w-[760px] rounded-lg border border-border bg-card shadow-surface">
          {actions.map((action) => (
            <li key={action.username} className="border-b border-divider last:border-b-0">
              <Link
                href={healthHref(action.username)}
                className="flex items-center gap-4 px-3.5 py-2.5 text-sm transition-colors duration-base ease-out-expo hover:bg-row-hover"
              >
                {/* Red when the account is down or cannot log on, peach while it still runs. */}
                <span
                  aria-hidden
                  className={cn("size-2 shrink-0 rounded-full", TONE_BG[action.tone])}
                />
                <span className="w-[150px] shrink-0 truncate font-medium sm:w-[200px]">
                  {action.username}
                </span>
                <span className="min-w-0 flex-1 truncate text-muted-foreground">
                  {action.reason}
                </span>
                <ChevronRight className="size-4 shrink-0 text-muted-foreground" aria-hidden />
              </Link>
            </li>
          ))}
        </ul>
      )}
    </section>
  );
}

/** "6 days ago", …, "Last 24 h" for a band of `days` cells, oldest first. */
function dayName(index: number, days: number): string {
  const ago = days - 1 - index;
  if (ago === 0) return "Last 24 h";
  return `${String(ago)} ${ago === 1 ? "day" : "days"} ago`;
}

/** One cell per day, oldest first, coloured by its uptime. */
function DayBand({ account }: { account: AccountMetrics }): React.JSX.Element {
  const cells = account.dailyUptime.map((percent, index, all) => ({
    name: dayName(index, all.length),
    percent,
    label: `${dayName(index, all.length)}: ${percent === null ? "no data" : formatUptime(percent)}`,
  }));

  return (
    <span
      role="img"
      aria-label={`Uptime by day, oldest first. ${cells.map((cell) => cell.label).join(", ")}`}
      className="flex gap-1"
    >
      {cells.map((cell) => (
        <span
          key={cell.name}
          title={cell.label}
          className={cn("h-5 w-3 rounded-[3px]", TONE_BG[uptimeTone(cell.percent)])}
        />
      ))}
    </span>
  );
}

function LastWeek({ report, now }: { report: FleetReport; now: Date }): React.JSX.Element {
  return (
    <section aria-labelledby="fleet-week" className="flex flex-col gap-2.5">
      <h2 id="fleet-week" className="shelf-title">
        Last 7 days
      </h2>
      {/* A data table scrolls sideways; browsers make such a scroller keyboard-focusable. */}
      <div role="region" aria-labelledby="fleet-week" className="overflow-x-auto">
        <Table className="min-w-[720px] table-fixed">
          <TableHeader>
            <TableRow>
              <TableHead scope="col" className={cn(HEAD, "w-[200px]")}>
                Account
              </TableHead>
              <TableHead scope="col" className={cn(HEAD, "w-[170px]")}>
                Status
              </TableHead>
              <TableHead scope="col" className={HEAD}>
                Uptime
              </TableHead>
              <TableHead scope="col" className={cn(HEAD, "w-[120px] text-right")}>
                Reconnects
              </TableHead>
              <TableHead scope="col" className={cn(HEAD, "w-[140px]")}>
                Last claim
              </TableHead>
            </TableRow>
          </TableHeader>
          <TableBody>
            {report.accounts.map((account) => (
              <TableRow key={account.username}>
                <TableRowHeader className="truncate px-4">
                  <Link href={healthHref(account.username)} className="font-medium hover:underline">
                    {account.username}
                  </Link>
                </TableRowHeader>
                <TableCell className="px-4">
                  <StatusLabel status={account.status} />
                </TableCell>
                <TableCell className="px-4">
                  <span className="flex items-center gap-3">
                    <DayBand account={account} />
                    <span className="tabular-nums">{formatUptime(account.uptimePercent)}</span>
                  </span>
                </TableCell>
                <TableCell className="px-4 text-right tabular-nums">{account.reconnects}</TableCell>
                <TableCell className="px-4 text-muted-foreground">
                  {account.lastClaimAt === null
                    ? "None"
                    : formatRelativeTime(account.lastClaimAt, now)}
                </TableCell>
              </TableRow>
            ))}
          </TableBody>
        </Table>
      </div>
    </section>
  );
}

function Fleet({ report }: { report: FleetReport }): React.JSX.Element {
  const now = new Date();
  // The tile links to the first failing integration's row in Settings.
  const failing = failingWebhooks(report.webhooks)[0];

  return (
    <>
      <section className="flex flex-col gap-3">
        <p className="text-sm font-semibold text-muted-foreground">Fleet</p>
        <h1 className={cn(TITLE, "tabular-nums")}>
          {report.online}/{report.total} online
        </h1>
      </section>

      <NeedsAction report={report} nowMs={now.getTime()} />

      <StatStrip
        className="grid-cols-2 lg:grid-cols-4"
        stats={[
          { label: "Signed-in sessions", value: String(report.process.activeSessions) },
          { label: "Process uptime", value: formatHours(report.process.uptimeSeconds / 60) },
          { label: "Memory", value: formatMegabytes(report.process.memoryBytes) },
          {
            label: "Integrations",
            value: webhookSummary(report.webhooks),
            ...(failing && { failed: true, href: integrationHref(failing.id) }),
          },
        ]}
      />

      <LastWeek report={report} now={now} />
    </>
  );
}

function FleetBody({ load }: { load: FleetLoad }): React.JSX.Element {
  if (load.state === "failed") {
    return <ErrorBanner message={load.message} />;
  }
  if (load.state === "loading") {
    return (
      <div aria-busy className="flex flex-col gap-6">
        <span className="sr-only">Loading the fleet</span>
        <div className="h-14 w-72 rounded-md bg-secondary motion-safe:animate-pulse" />
        <div className="h-32 rounded-lg bg-secondary motion-safe:animate-pulse" />
      </div>
    );
  }
  if (load.report.total === 0) {
    return (
      <p className="text-muted-foreground">
        No Steam account linked yet.{" "}
        <Link href="/manage" className="text-foreground underline">
          Add one
        </Link>{" "}
        to see it here.
      </p>
    );
  }
  return <Fleet report={load.report} />;
}

/** Admin only: how the whole fleet runs, and which accounts to open first. */
export default function FleetPage(): React.JSX.Element {
  const load = useFleetMetrics();

  return (
    <div className="min-h-dvh">
      <SiteHeader />

      <main className={`${PAGE_CONTAINER} flex flex-col gap-8 pt-6 pb-16`}>
        {/* With accounts, the "X/Y online" line is the heading. */}
        {(load.state !== "ready" || load.report.total === 0) && <h1 className={TITLE}>Fleet</h1>}
        <FleetBody load={load} />
      </main>
    </div>
  );
}
