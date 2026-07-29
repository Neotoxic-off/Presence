"use client";

import { useCallback, useEffect, useState } from "react";
import { Lock, Pin, PinOff, Trophy } from "lucide-react";

import {
  listAchievements,
  pinAchievement,
  type Achievement,
  type AchievementCounter,
  type AchievementProgress,
} from "@/lib/api";
import { Button } from "@/components/ui/button";
import { Card, CardContent } from "@/components/ui/card";
import { cn } from "@/lib/utils";

type Filter = "locked" | "unlocked" | "all";

const FILTER_LABELS: Record<Filter, string> = {
  locked: "To unlock",
  unlocked: "Unlocked",
  all: "All",
};

/** Counter of a still-locked achievement — nothing to chase once it's unlocked. */
function activeCounter(achievement: Achievement): AchievementCounter | null {
  if (achievement.unlocked || !achievement.counter) {
    return null;
  }
  return achievement.counter.max > achievement.counter.min
    ? achievement.counter
    : null;
}

function counterPercent(counter: AchievementCounter): number {
  const span = counter.max - counter.min;
  return Math.min(100, Math.max(0, ((counter.current - counter.min) / span) * 100));
}

/** Steam counters are floats; drop the decimals on whole numbers ("3 / 10"). */
function counterLabel(counter: AchievementCounter): string {
  const round = (value: number) =>
    Number.isInteger(value) ? String(value) : value.toFixed(1);
  return `${round(counter.current)} / ${round(counter.max)}`;
}

/** Thin bar + "3 / 10" for an achievement that counts something. */
function CounterBar({
  counter,
  className,
}: {
  counter: AchievementCounter;
  className?: string;
}) {
  return (
    <div className={cn("flex items-center gap-2", className)}>
      <div className="h-1 flex-1 rounded-full bg-secondary/80">
        <div
          className="h-1 rounded-full bg-primary/70 transition-[width] duration-500"
          style={{ width: `${Math.max(2, counterPercent(counter))}%` }}
        />
      </div>
      <span className="shrink-0 text-[11px] tabular-nums text-muted-foreground">
        {counterLabel(counter)}
      </span>
    </div>
  );
}

/**
 * Percent of owners holding the achievement, coloured by how rare that makes
 * it — the list is already ordered easiest first, this makes the tail obvious
 * at a glance.
 */
function rarityClass(percent: number | null): string {
  if (percent === null) {
    return "text-muted-foreground";
  }
  if (percent >= 50) {
    return "text-muted-foreground";
  }
  if (percent >= 20) {
    return "text-foreground";
  }
  if (percent >= 5) {
    return "text-primary";
  }
  return "text-primary font-semibold";
}

function iconUrl(appId: number, achievement: Achievement): string | null {
  const icon = achievement.unlocked
    ? achievement.icon
    : (achievement.iconGray ?? achievement.icon);
  return icon ? `/api/apps/${appId}/achievement/${icon}` : null;
}

function AchievementIcon({
  appId,
  achievement,
  size = "size-10",
}: {
  appId: number;
  achievement: Achievement;
  size?: string;
}) {
  const [failed, setFailed] = useState(false);
  const url = iconUrl(appId, achievement);

  if (!url || failed) {
    return (
      <div
        aria-hidden
        className={cn(
          "flex shrink-0 items-center justify-center rounded-md border border-border/60 bg-secondary/60 text-muted-foreground",
          size,
        )}
      >
        {achievement.unlocked ? (
          <Trophy className="size-4" />
        ) : (
          <Lock className="size-4" />
        )}
      </div>
    );
  }

  return (
    // eslint-disable-next-line @next/next/no-img-element
    <img
      src={url}
      alt=""
      loading="lazy"
      onError={() => setFailed(true)}
      className={cn(
        "shrink-0 rounded-md border border-border/60 object-cover",
        !achievement.unlocked && "opacity-70",
        size,
      )}
    />
  );
}

interface AchievementsProps {
  username: string;
  appId: number;
  /** Live counts pushed by the accounts stream; drives the refetch. */
  progress: AchievementProgress | null;
  pinnedApiName: string | null;
  onError: (message: string) => void;
}

/**
 * Achievements of the boosted game: overall progress, then the list ordered
 * easiest first (most owners hold it). Picking one pins it as the current
 * objective; the unlock state follows the live session on its own.
 */
export function Achievements({
  username,
  appId,
  progress,
  pinnedApiName,
  onError,
}: AchievementsProps) {
  const [achievements, setAchievements] = useState<Achievement[]>([]);
  const [ready, setReady] = useState(true);
  const [connected, setConnected] = useState(false);
  const [loading, setLoading] = useState(true);
  const [filter, setFilter] = useState<Filter>("locked");

  const unlockedCount = progress?.unlocked ?? 0;
  const total = progress?.total ?? 0;

  const load = useCallback(async () => {
    try {
      const result = await listAchievements(username);
      setAchievements(result.achievements);
      setReady(result.ready);
      setConnected(result.connected);
    } catch (err) {
      onError(err instanceof Error ? err.message : "Request failed");
    } finally {
      setLoading(false);
    }
  }, [username, onError]);

  // Refetch whenever the counts move: the stream carries the totals, the list
  // itself is too big to push on every frame.
  useEffect(() => {
    void load();
  }, [load, unlockedCount, total, appId]);

  async function togglePin(apiName: string) {
    const next = apiName === pinnedApiName ? null : apiName;
    try {
      await pinAchievement(username, next);
    } catch (err) {
      onError(err instanceof Error ? err.message : "Request failed");
    }
  }

  if (loading) {
    return null;
  }

  if (!ready || total === 0) {
    return (
      <Card className="rise-in">
        <CardContent className="space-y-1 p-4 sm:p-5">
          <p className="text-[11px] font-medium uppercase tracking-[0.2em] text-muted-foreground">
            Achievements
          </p>
          <p className="text-xs text-muted-foreground">
            {ready
              ? "This game ships no achievements."
              : connected
                ? "Steam returned no achievements for this game on this account — it likely doesn't own it."
                : "Read from the live session — available once the account is connected."}
          </p>
        </CardContent>
      </Card>
    );
  }

  const percent = total > 0 ? (unlockedCount / total) * 100 : 0;
  const pinned = progress?.pinned ?? null;
  const pinnedCounter = pinned ? activeCounter(pinned) : null;
  const visible = achievements.filter((achievement) =>
    filter === "all"
      ? true
      : filter === "locked"
        ? !achievement.unlocked
        : achievement.unlocked,
  );

  return (
    <Card className="rise-in">
      <CardContent className="space-y-4 p-4 sm:p-5">
        <div className="flex flex-wrap items-center justify-between gap-x-3 gap-y-2">
          <div className="flex min-w-0 flex-wrap items-baseline gap-x-2.5 gap-y-1">
            <p className="text-[11px] font-medium uppercase tracking-[0.2em] text-muted-foreground">
              Achievements
            </p>
            <p className="text-2xl font-bold leading-none tabular-nums">
              {unlockedCount}
              <span className="text-base font-medium text-muted-foreground">
                {" / "}
                {total}
              </span>
            </p>
            <p className="text-xs text-muted-foreground tabular-nums">
              {percent.toFixed(0)} % · {total - unlockedCount} left
            </p>
          </div>
          <div className="flex items-center gap-1.5">
            {(Object.keys(FILTER_LABELS) as Filter[]).map((option) => (
              <Button
                key={option}
                size="sm"
                variant={filter === option ? "secondary" : "ghost"}
                onClick={() => setFilter(option)}
              >
                {FILTER_LABELS[option]}
              </Button>
            ))}
          </div>
        </div>

        <div className="h-1.5 rounded-full bg-secondary/80">
          <div
            className="h-1.5 rounded-full bg-primary/70 transition-[width] duration-500"
            style={{ width: `${Math.max(percent > 0 ? 2 : 0, percent)}%` }}
          />
        </div>

        {pinned && (
          <div className="flex items-center gap-3 rounded-lg border border-primary/40 bg-primary/5 p-3">
            <AchievementIcon
              appId={appId}
              achievement={pinned}
              size="size-12"
            />
            <div className="min-w-0 flex-1">
              <p className="text-[11px] font-medium uppercase tracking-[0.2em] text-primary">
                Chasing
              </p>
              <p className="truncate text-sm font-semibold">{pinned.name}</p>
              {pinned.description && (
                <p className="truncate text-xs text-muted-foreground">
                  {pinned.description}
                </p>
              )}
              {pinnedCounter && (
                <CounterBar counter={pinnedCounter} className="mt-1.5" />
              )}
            </div>
            <p
              className={cn(
                "hidden shrink-0 text-sm tabular-nums xs:block",
                rarityClass(pinned.globalPercent),
              )}
              title="Share of players who unlocked it"
            >
              {pinned.globalPercent === null
                ? "—"
                : `${pinned.globalPercent.toFixed(1)} %`}
            </p>
            <Button
              size="icon"
              variant="ghost"
              aria-label="Unpin achievement"
              title="Stop chasing this one"
              onClick={() => void togglePin(pinned.apiName)}
            >
              <PinOff />
            </Button>
          </div>
        )}

        <p className="hidden pr-1 text-right text-[10px] uppercase tracking-wider text-muted-foreground sm:block">
          % of players
        </p>

        <div className="max-h-[26rem] space-y-1 overflow-y-auto pr-1">
          {visible.length === 0 ? (
            <p className="py-4 text-center text-xs text-muted-foreground">
              {filter === "locked"
                ? "Everything unlocked. 🏆"
                : "Nothing to show here yet."}
            </p>
          ) : (
            visible.map((achievement) => {
              const isPinned = achievement.apiName === pinnedApiName;
              const counter = activeCounter(achievement);
              return (
                <button
                  key={achievement.apiName}
                  type="button"
                  onClick={() => void togglePin(achievement.apiName)}
                  title={isPinned ? "Stop chasing this one" : "Chase this one"}
                  className={cn(
                    "flex w-full items-center gap-3 rounded-lg border border-transparent p-2 text-left transition-colors hover:border-border/60 hover:bg-secondary/40",
                    isPinned && "border-primary/40 bg-primary/5",
                  )}
                >
                  <AchievementIcon appId={appId} achievement={achievement} />
                  <div className="min-w-0 flex-1">
                    <div className="flex items-center gap-1.5">
                      <p
                        className={cn(
                          "truncate text-sm",
                          achievement.unlocked
                            ? "text-muted-foreground line-through decoration-muted-foreground/40"
                            : "font-medium",
                        )}
                      >
                        {achievement.name}
                      </p>
                      {isPinned && (
                        <Pin className="size-3 shrink-0 text-primary" />
                      )}
                    </div>
                    <p className="truncate text-xs text-muted-foreground">
                      {achievement.hidden && !achievement.description
                        ? "Hidden achievement"
                        : (achievement.description ?? "")}
                    </p>
                    {counter && <CounterBar counter={counter} className="mt-1" />}
                  </div>
                  <p
                    className={cn(
                      "shrink-0 text-sm tabular-nums",
                      rarityClass(achievement.globalPercent),
                    )}
                    title="Share of players who unlocked it"
                  >
                    {achievement.globalPercent === null
                      ? "—"
                      : `${achievement.globalPercent.toFixed(1)} %`}
                  </p>
                </button>
              );
            })
          )}
        </div>
      </CardContent>
    </Card>
  );
}
