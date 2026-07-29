"use client";

import { useEffect, useMemo, useState } from "react";
import { ChevronLeft, ChevronRight } from "lucide-react";

import { listEvents, type ActivityEvent } from "@/lib/api";
import { cn } from "@/lib/utils";
import { Button } from "@/components/ui/button";
import { Card, CardContent, CardHeader, CardTitle } from "@/components/ui/card";

const PAGE_SIZE = 8;

const LEVEL_DOTS: Record<string, string> = {
  success: "bg-success",
  warning: "bg-warning",
  error: "bg-destructive",
  info: "bg-primary",
  muted: "bg-muted-foreground/50",
};

function timeAgo(iso: string): string {
  const seconds = Math.max(0, (Date.now() - new Date(iso).getTime()) / 1000);
  if (seconds < 60) return "just now";
  const minutes = Math.floor(seconds / 60);
  if (minutes < 60) return `${minutes} min ago`;
  const hours = Math.floor(minutes / 60);
  if (hours < 24) return `${hours} h ago`;
  return `${Math.floor(hours / 24)} d ago`;
}

interface ActivityLogProps {
  // Bumped by the parent on each SSE tick so the log refetches when state changes.
  refreshKey: number;
}

export function ActivityLog({ refreshKey }: ActivityLogProps) {
  const [events, setEvents] = useState<ActivityEvent[] | null>(null);
  const [page, setPage] = useState(0);

  useEffect(() => {
    let cancelled = false;
    listEvents(200)
      .then((list) => {
        if (!cancelled) setEvents(list);
      })
      .catch(() => {
        if (!cancelled) setEvents([]);
      });
    return () => {
      cancelled = true;
    };
  }, [refreshKey]);

  const pageCount = events ? Math.max(1, Math.ceil(events.length / PAGE_SIZE)) : 1;

  // Keep the page in range as data changes.
  useEffect(() => {
    setPage((current) => Math.min(current, pageCount - 1));
  }, [pageCount]);

  const visible = useMemo(
    () => events?.slice(page * PAGE_SIZE, page * PAGE_SIZE + PAGE_SIZE) ?? [],
    [events, page],
  );

  return (
    <Card className="rise-in">
      <CardHeader className="flex-row items-center justify-between space-y-0 p-4 pb-4 sm:p-6 sm:pb-4">
        <CardTitle className="text-[11px] font-semibold uppercase tracking-[0.25em] text-muted-foreground">
          Activity log
        </CardTitle>
        {events && events.length > PAGE_SIZE && (
          <div className="flex items-center gap-2">
            <span className="text-[11px] tabular-nums text-muted-foreground/70">
              {page + 1} / {pageCount}
            </span>
            <Button
              size="icon"
              variant="ghost"
              aria-label="Newer events"
              disabled={page === 0}
              onClick={() => setPage((current) => Math.max(0, current - 1))}
            >
              <ChevronLeft />
            </Button>
            <Button
              size="icon"
              variant="ghost"
              aria-label="Older events"
              disabled={page >= pageCount - 1}
              onClick={() => setPage((current) => Math.min(pageCount - 1, current + 1))}
            >
              <ChevronRight />
            </Button>
          </div>
        )}
      </CardHeader>
      <CardContent className="p-0">
        {events === null ? (
          <ul className="divide-y divide-border/70 border-t border-border/70">
            {[0, 1, 2].map((index) => (
              <li key={index} className="flex animate-pulse items-center gap-3 px-4 py-3.5 sm:px-6">
                <div className="size-2 rounded-full bg-secondary/60" />
                <div className="h-3 w-48 rounded bg-secondary/50" />
              </li>
            ))}
          </ul>
        ) : events.length === 0 ? (
          <p className="px-4 pb-6 text-sm text-muted-foreground sm:px-6">No activity yet.</p>
        ) : (
          <ul className="divide-y divide-border/70 border-t border-border/70 py-1">
            {visible.map((event, index) => (
              <li
                key={`${event.timestamp}-${page}-${index}`}
                className="flex items-center gap-3 px-4 py-3.5 text-sm sm:px-6"
              >
                <span
                  className={cn(
                    "size-2 shrink-0 rounded-full",
                    LEVEL_DOTS[event.level] ?? LEVEL_DOTS.muted,
                  )}
                  aria-hidden
                />
                <span className="min-w-0 flex-1 truncate">
                  <span className="font-medium">{event.username}</span>
                  <span className="mx-1.5 text-border">·</span>
                  <span className="text-muted-foreground">{event.message}</span>
                </span>
                <span className="shrink-0 text-xs text-muted-foreground/70">
                  {timeAgo(event.timestamp)}
                </span>
              </li>
            ))}
          </ul>
        )}
      </CardContent>
    </Card>
  );
}
