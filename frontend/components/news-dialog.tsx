"use client";

import { ExternalLink } from "lucide-react";

import { getNews, getNewsHeadlines, safeNewsUrl, updatedAppIds } from "@/lib/insights-plus";
import { Dialog } from "@/components/ui/dialog";
import { RelativeTime } from "@/components/ui/relative-time";
import { useInsight } from "@/components/steam-insight-card";

interface NewsDialogProps {
  appId: number;
  name: string;
  onClose: () => void;
}

/** The games patched this week; empty while loading or when the news can't be read. */
export function useUpdatedGames(nowMs: number): ReadonlySet<number> {
  const { insight } = useInsight("headlines", getNewsHeadlines);
  return updatedAppIds(insight.state === "ready" ? insight.value : [], nowMs);
}

/** The latest patch notes of one game, as plain text: Steam's HTML never reaches the page. */
export function NewsDialog({ appId, name, onClose }: NewsDialogProps): React.JSX.Element {
  const { insight } = useInsight(String(appId), getNews);

  return (
    <Dialog
      title={`${name} — patch notes`}
      onClose={onClose}
      className="w-[min(36rem,calc(100vw-2rem))]"
    >
      <div className="flex flex-col gap-4 px-5 py-4" aria-busy={insight.state === "loading"}>
        {insight.state === "loading" && (
          <p role="status" className="text-[13px] text-muted-foreground">
            Loading…
          </p>
        )}
        {insight.state === "failed" && (
          <p role="status" className="text-[13px] text-muted-foreground">
            {insight.failure.kind === "failed" ? insight.failure.message : "No news yet."}
          </p>
        )}
        {insight.state === "ready" &&
          insight.value.items.map((item) => {
            const url = safeNewsUrl(item.url);
            return (
              <article key={item.gid} className="flex flex-col gap-1.5">
                <h3 className="text-sm font-semibold">{item.title}</h3>
                <p className="text-xs text-muted-foreground">
                  <RelativeTime iso={item.date} now={new Date()} />
                </p>
                <p className="text-[13px] whitespace-pre-line">{item.summary}</p>
                {url !== null && (
                  <a
                    href={url}
                    target="_blank"
                    rel="noreferrer"
                    className="inline-flex items-center gap-1 self-start text-[13px] underline-offset-4 hover:underline"
                  >
                    Read on Steam <ExternalLink className="size-3" aria-hidden />
                  </a>
                )}
              </article>
            );
          })}
      </div>
    </Dialog>
  );
}
