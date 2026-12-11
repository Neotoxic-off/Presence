"use client";

import { useEffect, useState } from "react";
import { Gift } from "lucide-react";

import { listOtherStoreGiveaways, type StoreGiveaway } from "@/lib/api";
import { Badge } from "@/components/ui/badge";
import { Card, CardContent } from "@/components/ui/card";
import { ErrorBanner } from "@/components/error-banner";

function formatDate(iso: string): string {
  return new Date(iso).toLocaleString(undefined, {
    day: "numeric",
    month: "short",
    hour: "2-digit",
    minute: "2-digit",
  });
}

function GiveawayRow({ giveaway }: { giveaway: StoreGiveaway }): React.JSX.Element {
  return (
    <li className="flex items-center gap-3">
      <Badge variant="muted" className="shrink-0">
        {giveaway.store}
      </Badge>
      <a
        href={giveaway.url}
        target="_blank"
        rel="noreferrer"
        className="min-w-0 flex-1 truncate text-sm hover:text-primary hover:underline"
      >
        {giveaway.title}
      </a>
      <span className="shrink-0 text-xs text-muted-foreground">
        {giveaway.upcoming
          ? `Starts ${formatDate(giveaway.startDate)}`
          : `Ends ${formatDate(giveaway.endDate)}`}
      </span>
    </li>
  );
}

/**
 * Free-to-keep games on other launchers. Alerts only: the backend never logs
 * into those stores, so each one is claimed by hand from its store page.
 */
export function OtherStoresCard(): React.JSX.Element | null {
  const [giveaways, setGiveaways] = useState<StoreGiveaway[]>([]);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    listOtherStoreGiveaways()
      .then(setGiveaways)
      .catch((err: unknown) => {
        setError(
          `Other stores' giveaways: ${err instanceof Error ? err.message : "Request failed"}`,
        );
      });
  }, []);

  if (error) {
    return <ErrorBanner message={error} />;
  }

  if (giveaways.length === 0) {
    return null;
  }

  return (
    <Card className="rise-in">
      <CardContent className="space-y-3 p-4 sm:p-5">
        <p className="flex items-center gap-1.5 text-[11px] font-medium uppercase tracking-[0.2em] text-muted-foreground">
          <Gift className="size-3.5" /> Free on other stores · {giveaways.length}
        </p>
        <ul className="space-y-2">
          {giveaways.map((giveaway) => (
            <GiveawayRow key={giveaway.key} giveaway={giveaway} />
          ))}
        </ul>
      </CardContent>
    </Card>
  );
}
