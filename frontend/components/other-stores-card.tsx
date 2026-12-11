"use client";

import Image from "next/image";
import { Gift } from "lucide-react";
import { useEffect, useState } from "react";

import { listOtherStoreGiveaways, type StoreGiveaway } from "@/lib/api";
import { ErrorBanner } from "@/components/error-banner";

function formatDate(iso: string): string {
  return new Date(iso).toLocaleString(undefined, {
    day: "numeric",
    month: "short",
    hour: "2-digit",
    minute: "2-digit",
  });
}

/** The giveaway's artwork through the backend's same-origin proxy; nothing when it has none. */
function GiveawayImage({ giveaway }: { giveaway: StoreGiveaway }): React.JSX.Element | null {
  const [failed, setFailed] = useState(false);

  if (giveaway.imageUrl === null || failed) {
    return null;
  }

  return (
    // Same-origin artwork the backend already caches: served as is, behind the session.
    <Image
      unoptimized
      src={`/api/free-games/other/image?key=${encodeURIComponent(giveaway.key)}`}
      alt=""
      width={1920}
      height={1080}
      className="h-10 w-[72px] shrink-0 rounded-[3px] object-cover"
      onError={() => {
        setFailed(true);
      }}
    />
  );
}

function GiveawayRow({ giveaway }: { giveaway: StoreGiveaway }): React.JSX.Element {
  return (
    <li className="flex items-center gap-3 border-b border-divider px-3 py-2 last:border-b-0">
      <GiveawayImage key={giveaway.key} giveaway={giveaway} />
      <div className="min-w-0 flex-1">
        <a
          href={giveaway.url}
          target="_blank"
          rel="noreferrer"
          className="block truncate hover:underline"
        >
          {giveaway.title}
        </a>
        <p className="truncate text-[13px] text-muted-foreground">
          {giveaway.store}
          {" · "}
          <span className="font-mono text-xs">
            {giveaway.upcoming
              ? `Starts ${formatDate(giveaway.startDate)}`
              : `Ends ${formatDate(giveaway.endDate)}`}
          </span>
        </p>
      </div>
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
    <section aria-labelledby="other-stores-heading" className="flex flex-col gap-2.5">
      <h2
        id="other-stores-heading"
        className="flex items-center gap-2 text-base leading-8 font-semibold"
      >
        <Gift className="size-4 shrink-0 text-muted-foreground" aria-hidden />
        Free on other stores
        <span className="font-normal text-muted-foreground">{giveaways.length}</span>
      </h2>
      <ul className="rounded-lg border border-border bg-card">
        {giveaways.map((giveaway) => (
          <GiveawayRow key={giveaway.key} giveaway={giveaway} />
        ))}
      </ul>
      <p className="text-[13px] text-muted-foreground">
        Alerts only. Claim each one from its store page.
      </p>
    </section>
  );
}
