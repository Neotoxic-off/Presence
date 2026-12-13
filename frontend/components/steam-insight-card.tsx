"use client";

import { useEffect, useState } from "react";
import { Power, RefreshCw } from "lucide-react";

import { insightFailureOf, type InsightFailure } from "@/lib/steam-insights";
import { Button } from "@/components/ui/button";

export type Insight<T> =
  | { readonly state: "loading" }
  | { readonly state: "ready"; readonly value: T }
  | { readonly state: "failed"; readonly failure: InsightFailure };

interface InsightLoad<T> {
  insight: Insight<T>;
  /** A reload is running; the last answer stays on screen meanwhile. */
  pending: boolean;
  reload: () => void;
}

/** Loads one insight of the account on mount, and again on reload(). */
export function useInsight<T>(
  username: string,
  load: (username: string) => Promise<T>,
): InsightLoad<T> {
  const [insight, setInsight] = useState<Insight<T>>({ state: "loading" });
  const [pending, setPending] = useState(false);
  const [attempt, setAttempt] = useState(0);

  useEffect(() => {
    let current = true;
    const settle = (next: Insight<T>): void => {
      if (current) {
        setInsight(next);
        setPending(false);
      }
    };
    load(username).then(
      (value) => {
        settle({ state: "ready", value });
      },
      (error: unknown) => {
        settle({ state: "failed", failure: insightFailureOf(error) });
      },
    );
    return (): void => {
      current = false;
    };
  }, [username, load, attempt]);

  return {
    insight,
    pending,
    reload: (): void => {
      setPending(true);
      setAttempt((value) => value + 1);
    },
  };
}

function FailureState({
  failure,
  pending,
  onRetry,
}: {
  failure: InsightFailure;
  pending: boolean;
  onRetry: () => void;
}): React.JSX.Element {
  if (failure.kind === "not-running") {
    return (
      <p role="status" className="flex items-center gap-2 text-[13px] text-muted-foreground">
        <Power className="size-3.5 shrink-0" aria-hidden />
        Start the account to see this.
      </p>
    );
  }
  return (
    <div className="flex flex-wrap items-center justify-between gap-3">
      <p role="status" className="text-[13px] text-destructive">
        {pending ? "Trying again…" : failure.message}
      </p>
      <Button size="sm" variant="outline" onClick={onRetry}>
        <RefreshCw /> Retry
      </Button>
    </div>
  );
}

interface InsightCardProps<T> {
  id: string;
  title: string;
  // shortcut: ignored, card titles carry no icon; drop it once account-tab and steam-tab stop passing one.
  icon?: React.ReactNode;
  load: InsightLoad<T>;
  /** Controls at the end of the title row, shown once there is data. */
  actions?: React.ReactNode;
  children: (value: T) => React.ReactNode;
}

/**
 * One card of the Steam tab: a titled section with its own loading,
 * "account stopped" and failure states, so each card fails on its own.
 */
export function InsightCard<T>({
  id,
  title,
  load,
  actions,
  children,
}: InsightCardProps<T>): React.JSX.Element {
  const { insight, pending, reload } = load;

  return (
    <section
      aria-labelledby={id}
      aria-busy={insight.state === "loading" || pending}
      className="flex flex-col rounded-lg border border-border bg-card"
    >
      <div className="flex min-h-11 items-center justify-between gap-3 border-b border-divider px-3.5 py-1.5">
        <h2 id={id} tabIndex={-1} className="text-[17px] font-semibold">
          {title}
        </h2>
        {insight.state === "ready" && actions}
      </div>
      <div className="flex flex-col gap-3 px-3.5 py-3">
        {insight.state === "loading" && (
          <div role="status" className="flex flex-col gap-2">
            <span className="sr-only">Loading…</span>
            <div
              aria-hidden
              className="h-6 w-1/3 rounded-sm bg-secondary motion-safe:animate-pulse"
            />
            <div
              aria-hidden
              className="h-3 w-3/4 rounded-sm bg-secondary motion-safe:animate-pulse"
            />
            <div
              aria-hidden
              className="h-3 w-1/2 rounded-sm bg-secondary motion-safe:animate-pulse"
            />
          </div>
        )}
        {insight.state === "failed" && (
          <FailureState failure={insight.failure} pending={pending} onRetry={reload} />
        )}
        {insight.state === "ready" && children(insight.value)}
      </div>
    </section>
  );
}
