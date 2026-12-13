"use client";

import { useState } from "react";
import { Newspaper } from "lucide-react";

import { formatHours } from "@/lib/format";
import { getPlaytime, sortGames, type PlayedGame, type PlaytimeOrder } from "@/lib/insights-plus";
import { cn } from "@/lib/utils";
import { GameCapsule } from "@/components/game-capsule";
import { ArtBadge } from "@/components/game-tile";
import { NewsDialog, useUpdatedGames } from "@/components/news-dialog";
import { InsightCard, useInsight } from "@/components/steam-insight-card";
import { Button } from "@/components/ui/button";
import { EmptyState } from "@/components/ui/empty-state";
import { RelativeTime } from "@/components/ui/relative-time";

const ORDER_LABELS: Record<PlaytimeOrder, string> = { recent: "Recent", total: "Most played" };

function OrderToggle({
  order,
  onChange,
}: {
  order: PlaytimeOrder;
  onChange: (order: PlaytimeOrder) => void;
}): React.JSX.Element {
  return (
    <div
      role="group"
      aria-label="Sort games"
      className="inline-flex rounded-md border border-border p-0.5"
    >
      {(["recent", "total"] as const).map((option) => (
        <button
          key={option}
          type="button"
          aria-pressed={order === option}
          onClick={() => {
            onChange(option);
          }}
          className={cn(
            "h-7 rounded-sm px-2.5 text-[13px] transition-colors",
            order === option
              ? "bg-secondary text-foreground"
              : "text-muted-foreground hover:text-foreground",
          )}
        >
          {ORDER_LABELS[option]}
        </button>
      ))}
    </div>
  );
}

/** Games played in the last two weeks: last played, two-week and total hours, patch notes. */
export function LibraryCard({ username }: { username: string }): React.JSX.Element {
  const load = useInsight(username, getPlaytime);
  const [order, setOrder] = useState<PlaytimeOrder>("recent");
  const [reading, setReading] = useState<PlayedGame | null>(null);
  const now = new Date();
  const updated = useUpdatedGames(now.getTime());

  return (
    <InsightCard
      id="library-heading"
      title="Recently played"
      load={load}
      actions={<OrderToggle order={order} onChange={setOrder} />}
    >
      {(playtime) =>
        playtime.games.length === 0 ? (
          <EmptyState>Nothing played in the last two weeks.</EmptyState>
        ) : (
          <>
            <table className="w-full text-sm">
              <thead className="text-left text-xs text-muted-foreground">
                <tr>
                  <th scope="col" className="pb-2 font-medium">
                    Game
                  </th>
                  <th scope="col" className="pb-2 font-medium">
                    Last played
                  </th>
                  <th scope="col" className="pb-2 text-right font-medium">
                    2 weeks
                  </th>
                  <th scope="col" className="pb-2 text-right font-medium">
                    Total
                  </th>
                  <th scope="col" className="sr-only">
                    Patch notes
                  </th>
                </tr>
              </thead>
              <tbody>
                {sortGames(playtime.games, order).map((game) => (
                  <tr key={game.appId} className="border-t border-divider">
                    <td className="py-2 pr-3">
                      <div className="flex min-w-0 items-center gap-3">
                        <span className="relative shrink-0">
                          <GameCapsule appId={game.appId} className="h-[45px] w-[120px]" />
                          {updated.has(game.appId) && (
                            <span className="absolute bottom-1 left-1">
                              <ArtBadge>Updated</ArtBadge>
                            </span>
                          )}
                        </span>
                        <span className="min-w-0 truncate">{game.name}</span>
                      </div>
                    </td>
                    <td className="py-2 pr-3 text-[13px] text-muted-foreground">
                      {game.lastPlayed === null ? (
                        "—"
                      ) : (
                        <RelativeTime iso={game.lastPlayed} now={now} />
                      )}
                    </td>
                    <td className="py-2 text-right tabular-nums">
                      {formatHours(game.minutesTwoWeeks)}
                    </td>
                    <td className="py-2 text-right tabular-nums">
                      {formatHours(game.minutesTotal)}
                    </td>
                    <td className="py-2 pl-2 text-right">
                      <Button
                        size="icon"
                        variant="ghost"
                        aria-label={`Patch notes of ${game.name}`}
                        onClick={() => {
                          setReading(game);
                        }}
                      >
                        <Newspaper />
                      </Button>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
            <p className="text-[13px] text-muted-foreground">
              {playtime.ownedCount.toLocaleString("en-US")} games owned · read{" "}
              <RelativeTime iso={playtime.readAt} now={now} />
            </p>
            {reading !== null && (
              <NewsDialog
                appId={reading.appId}
                name={reading.name}
                onClose={() => {
                  setReading(null);
                }}
              />
            )}
          </>
        )
      }
    </InsightCard>
  );
}
