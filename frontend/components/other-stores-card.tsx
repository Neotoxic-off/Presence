"use client";

import Image from "next/image";
import { useEffect, useState } from "react";

import { listOtherStoreGiveaways, type StoreGiveaway } from "@/lib/api";
import { ErrorBanner } from "@/components/error-banner";
import { GameTile, Shelf, TileBadge } from "@/components/game-tile";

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
      onError={() => {
        setFailed(true);
      }}
    />
  );
}

function GiveawayTile({
  giveaway,
  index,
}: {
  giveaway: StoreGiveaway;
  index: number;
}): React.JSX.Element {
  return (
    <GameTile
      size="small"
      index={index}
      href={giveaway.url}
      external
      art={<GiveawayImage key={giveaway.key} giveaway={giveaway} />}
      chip={
        giveaway.upcoming
          ? `Starts ${formatDate(giveaway.startDate)}`
          : `Ends ${formatDate(giveaway.endDate)}`
      }
      badge={<TileBadge tone="peach">{giveaway.store}</TileBadge>}
      name={giveaway.title}
    />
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
    <Shelf
      id="other-stores-heading"
      title={
        <>
          Free on other stores
          <span className="font-normal text-muted-foreground tabular-nums">{giveaways.length}</span>
        </>
      }
    >
      <ul aria-label="Giveaways on other stores" className="shelf-row items-start">
        {giveaways.map((giveaway, index) => (
          <li key={giveaway.key}>
            <GiveawayTile giveaway={giveaway} index={index} />
          </li>
        ))}
      </ul>
      <p className="text-[13px] text-muted-foreground">
        Alerts only. Claim each one from its store page.
      </p>
    </Shelf>
  );
}
