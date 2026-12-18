"use client";

import { useEffect, useId, useRef, useState } from "react";
import Link from "next/link";
import { Bell, CircleCheck, CircleX, Info, type LucideIcon, TriangleAlert } from "lucide-react";

import {
  type AppNotification,
  type NotificationLevel,
  type NotificationPage,
  listNotifications,
  markNotificationsRead,
} from "@/lib/api";
import { formatRelativeTime } from "@/lib/format";
import { displayTitle, groupByDay, notificationHref, unreadBadge } from "@/lib/notifications";
import { toast } from "@/lib/toast";
import { cn } from "@/lib/utils";
import { Button } from "@/components/ui/button";

/** The badge refreshes this often while the tab is visible. */
const POLL_INTERVAL_MS = 60_000;

const LEVELS: Record<NotificationLevel, { icon: LucideIcon; className: string; label: string }> = {
  success: { icon: CircleCheck, className: "text-mint", label: "Success" },
  info: { icon: Info, className: "text-muted-foreground", label: "Info" },
  warning: { icon: TriangleAlert, className: "text-peach", label: "Warning" },
  error: { icon: CircleX, className: "text-destructive", label: "Error" },
};

const ROW_CLASS =
  "flex w-full items-start gap-3 rounded-md px-2.5 py-2.5 text-left transition-colors duration-fast ease-out-expo hover:bg-secondary";

interface NotificationRowProps {
  item: AppNotification;
  unread: boolean;
  now: Date;
}

function NotificationRow({ item, unread, now }: NotificationRowProps): React.JSX.Element {
  const level = LEVELS[item.level];
  const Icon = level.icon;

  return (
    <>
      <Icon aria-hidden className={cn("mt-0.5 size-4 shrink-0", level.className)} />
      <span className="min-w-0 flex-1">
        <span className="flex items-baseline gap-2">
          <span className="sr-only">{level.label}: </span>
          <span className={cn("truncate text-[14px]", unread ? "font-bold" : "font-semibold")}>
            {displayTitle(item.title)}
          </span>
          <time
            dateTime={item.at}
            className="ml-auto shrink-0 text-xs text-muted-foreground tabular-nums"
          >
            {formatRelativeTime(item.at, now)}
          </time>
        </span>
        {item.username && (
          <span className="block truncate text-[13px] text-foreground/80">{item.username}</span>
        )}
        {item.detail && (
          <span className="line-clamp-2 text-[13px] text-muted-foreground">{item.detail}</span>
        )}
      </span>
      {unread && (
        <span className="mt-2 size-1.5 shrink-0 rounded-full bg-foreground">
          <span className="sr-only">unread</span>
        </span>
      )}
    </>
  );
}

interface NotificationListProps {
  page: NotificationPage;
  now: Date;
  onPick: (focusBell: boolean) => void;
}

function NotificationList({ page, now, onPick }: NotificationListProps): React.JSX.Element {
  if (page.items.length === 0) {
    return (
      <p className="px-3 py-8 text-center text-[13px] text-muted-foreground">
        Nothing yet. Every alert sent to Discord also lands here.
      </p>
    );
  }

  const unreadIds = new Set(page.items.slice(0, page.unread).map((item) => item.id));

  return (
    <>
      {groupByDay(page.items, now).map((day) => (
        <section key={day.key} aria-label={day.label}>
          <h3 className="px-2.5 pt-3 pb-1 text-[11px] font-semibold tracking-[0.08em] text-muted-foreground uppercase">
            {day.label}
          </h3>
          <ul>
            {day.items.map((item, index) => (
              <li key={item.id} className="animate-rise" style={{ "--i": index }}>
                <NotificationLink
                  item={item}
                  unread={unreadIds.has(item.id)}
                  now={now}
                  onPick={onPick}
                />
              </li>
            ))}
          </ul>
        </section>
      ))}
    </>
  );
}

/** The account's tab for an account item; for an app-wide one, a button that only closes the panel. */
function NotificationLink({
  item,
  unread,
  now,
  onPick,
}: {
  item: AppNotification;
  unread: boolean;
  now: Date;
  onPick: (focusBell: boolean) => void;
}): React.JSX.Element {
  const href = notificationHref(item);

  return href !== null ? (
    <Link
      href={href}
      className={ROW_CLASS}
      onClick={() => {
        onPick(false);
      }}
    >
      <NotificationRow item={item} unread={unread} now={now} />
    </Link>
  ) : (
    <button
      type="button"
      className={ROW_CLASS}
      onClick={() => {
        onPick(true);
      }}
    >
      <NotificationRow item={item} unread={unread} now={now} />
    </button>
  );
}

// Each page mounts its own header: the last page shows the unread count at once on the next page.
let lastPage: NotificationPage | null = null;

/**
 * The header bell: unread count, and a panel of the notifications grouped by
 * day. Polls once a minute while the tab is visible, and on opening.
 */
export function NotificationBell({ className }: { className?: string }): React.JSX.Element {
  const [page, setPage] = useState<NotificationPage | null>(lastPage);
  const [now, setNow] = useState<Date | null>(() => lastPage && new Date());
  const [error, setError] = useState<string | null>(null);
  const [open, setOpen] = useState(false);
  const [marking, setMarking] = useState(false);
  // Bumped to refetch at once (on opening) and restart the poll.
  const [reloadKey, setReloadKey] = useState(0);
  const rootRef = useRef<HTMLDivElement>(null);
  const bellRef = useRef<HTMLButtonElement>(null);
  const panelId = useId();

  useEffect(() => {
    let cancelled = false;

    async function load(): Promise<void> {
      if (document.visibilityState !== "visible") {
        return;
      }
      try {
        const next = await listNotifications();
        lastPage = next;
        if (!cancelled) {
          setPage(next);
          setNow(new Date());
          setError(null);
        }
      } catch (err) {
        if (!cancelled) {
          setError(err instanceof Error ? err.message : "Request failed");
        }
      }
    }

    function refresh(): void {
      void load();
    }

    refresh();
    const timer = setInterval(refresh, POLL_INTERVAL_MS);
    // Catches up at once when the tab comes back.
    document.addEventListener("visibilitychange", refresh);
    return (): void => {
      cancelled = true;
      clearInterval(timer);
      document.removeEventListener("visibilitychange", refresh);
    };
  }, [reloadKey]);

  useEffect(() => {
    if (!open) return;

    function handleKeyDown(event: KeyboardEvent): void {
      if (event.key === "Escape") {
        setOpen(false);
        bellRef.current?.focus();
      }
    }

    function handlePointerDown(event: MouseEvent): void {
      if (event.target instanceof Node && !rootRef.current?.contains(event.target)) {
        setOpen(false);
      }
    }

    document.addEventListener("keydown", handleKeyDown);
    document.addEventListener("mousedown", handlePointerDown);
    return (): void => {
      document.removeEventListener("keydown", handleKeyDown);
      document.removeEventListener("mousedown", handlePointerDown);
    };
  }, [open]);

  async function markAllRead(): Promise<void> {
    const newest = page?.items[0];
    if (!newest) return;
    setMarking(true);
    try {
      await markNotificationsRead(newest.id);
      setPage((current) => (current ? { ...current, unread: 0 } : current));
    } catch (err) {
      toast(err instanceof Error ? err.message : "Could not mark the notifications read");
    } finally {
      setMarking(false);
    }
  }

  function pick(focusBell: boolean): void {
    setOpen(false);
    if (focusBell) {
      bellRef.current?.focus();
    }
  }

  const unread = page?.unread ?? 0;
  const badge = unreadBadge(unread);

  return (
    <div ref={rootRef} className={cn("relative shrink-0", className)}>
      <Button
        ref={bellRef}
        size="icon"
        variant="ghost"
        className="relative size-9"
        aria-label={unread > 0 ? `Notifications, ${unread} unread` : "Notifications"}
        aria-expanded={open}
        aria-controls={open ? panelId : undefined}
        onClick={() => {
          if (!open) setReloadKey((key) => key + 1);
          setOpen(!open);
        }}
      >
        <Bell aria-hidden />
        {badge && (
          <span
            key={badge}
            aria-hidden
            className="animate-pop absolute -top-0.5 -right-0.5 flex h-[18px] min-w-[18px] items-center justify-center rounded-full bg-foreground px-1 text-[10px] font-bold text-background tabular-nums ring-2 ring-background"
          >
            {badge}
          </span>
        )}
      </Button>

      {open && (
        <div
          id={panelId}
          role="region"
          aria-label="Notifications"
          className="animate-menu absolute top-full right-0 z-50 mt-2 flex max-h-[min(34rem,calc(100dvh-6rem))] w-[min(24rem,calc(100vw-2rem))] flex-col overflow-hidden rounded-tile border border-border bg-popover shadow-raised"
        >
          <div className="flex items-center justify-between gap-3 border-b border-divider px-4 py-3">
            <h2 className="font-bold">Notifications</h2>
            <Button
              size="sm"
              variant="ghost"
              disabled={unread === 0}
              pending={marking}
              onClick={() => {
                void markAllRead();
              }}
            >
              Mark all read
            </Button>
          </div>
          <div className="overflow-y-auto px-1.5 pb-2">
            {error && (
              <p role="alert" className="px-2.5 pt-3 text-[13px] text-destructive">
                {error}
              </p>
            )}
            {page && now ? (
              <NotificationList page={page} now={now} onPick={pick} />
            ) : (
              !error && (
                <p className="px-3 py-8 text-center text-[13px] text-muted-foreground">Loading…</p>
              )
            )}
          </div>
        </div>
      )}
    </div>
  );
}
