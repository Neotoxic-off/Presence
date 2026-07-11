"use client";

import { useEffect, useState } from "react";

import { listEvents, type ActivityEvent } from "@/lib/api";
import { cn } from "@/lib/utils";
import { Card, CardContent, CardHeader, CardTitle } from "@/components/ui/card";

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

  useEffect(() => {
    let cancelled = false;
    listEvents(40)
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

  return (
    <Card className="rise-in">
      <CardHeader className="pb-4">
        <CardTitle className="text-[11px] font-semibold uppercase tracking-[0.25em] text-muted-foreground">
          Activity log
        </CardTitle>
      </CardHeader>
      <CardContent className="p-0">
        {events === null ? (
          <ul className="divide-y divide-border/70 border-t border-border/70">
            {[0, 1, 2].map((index) => (
              <li key={index} className="flex animate-pulse items-center gap-3 px-6 py-3">
                <div className="size-2 rounded-full bg-secondary/60" />
                <div className="h-3 w-48 rounded bg-secondary/50" />
              </li>
            ))}
          </ul>
        ) : events.length === 0 ? (
          <p className="px-6 pb-6 text-sm text-muted-foreground">No activity yet.</p>
        ) : (
          <ul className="max-h-96 divide-y divide-border/70 overflow-y-auto border-t border-border/70 py-1">
            {events.map((event, index) => (
              <li
                key={`${event.timestamp}-${index}`}
                className="flex items-center gap-3 px-6 py-3.5 text-sm"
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
