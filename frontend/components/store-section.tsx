"use client";

import Image from "next/image";
import { useState } from "react";
import { Gift } from "lucide-react";

import type { Account } from "@/lib/api";
import { isLive } from "@/lib/account-summary";
import {
  claimPointsItems,
  getPoints,
  insightFailureOf,
  type FreePointsItem,
} from "@/lib/steam-insights";
import { toast } from "@/lib/toast";
import { FreeLicenses } from "@/components/free-licenses";
import { KeyRedeemer } from "@/components/key-redeemer";
import { useCan } from "@/components/session-gate";
import { InsightCard, useInsight } from "@/components/steam-insight-card";
import { DiscoveryCard } from "@/components/steam-progress-cards";
import { StoreLicensesCard } from "@/components/store-licenses-card";
import { TitledSection } from "@/components/titled-section";
import { WishlistCard } from "@/components/wishlist-card";
import { Button } from "@/components/ui/button";
import { ImageFallback } from "@/components/ui/image-fallback";

function ItemImage({ item }: { item: FreePointsItem }): React.JSX.Element {
  const [failed, setFailed] = useState(false);

  if (item.imageUrl === null || failed) {
    return (
      <ImageFallback className="size-10 rounded-md bg-background">
        <Gift />
      </ImageFallback>
    );
  }
  return (
    // Steam CDN artwork, already sized for the shop: served as is.
    <Image
      unoptimized
      src={item.imageUrl}
      alt=""
      width={40}
      height={40}
      className="size-10 shrink-0 rounded-md object-contain"
      onError={() => {
        setFailed(true);
      }}
    />
  );
}

function PointsCard({ username }: { username: string }): React.JSX.Element {
  const load = useInsight(username, getPoints);
  const [claiming, setClaiming] = useState(false);
  const [message, setMessage] = useState<string | null>(null);

  async function claim(): Promise<void> {
    setClaiming(true);
    try {
      setMessage(null);
      toast((await claimPointsItems(username)).message);
      load.reload();
    } catch (error) {
      const failure = insightFailureOf(error);
      setMessage(
        failure.kind === "not-running" ? "Start the account to claim items." : failure.message,
      );
    } finally {
      setClaiming(false);
    }
  }

  return (
    <InsightCard id="steam-points-heading" title="Points Shop" load={load}>
      {(points) => (
        <>
          <p className="flex items-baseline gap-1.5">
            <span className="text-2xl font-semibold tabular-nums">
              {points.balance.toLocaleString("en-US")}
            </span>
            <span className="text-[13px] text-muted-foreground">points</span>
          </p>
          {points.freeItems.length === 0 ? (
            <p className="text-[13px] text-muted-foreground">No free item to claim right now.</p>
          ) : (
            <ul aria-label="Free items" className="grid gap-2 xs:grid-cols-2">
              {points.freeItems.map((item) => (
                <li
                  key={item.defid}
                  className="flex items-center gap-2.5 rounded-lg bg-secondary px-2.5 py-2"
                >
                  <ItemImage item={item} />
                  <div className="min-w-0">
                    <p className="truncate text-[13px] font-medium">{item.name}</p>
                    <p className="truncate text-xs text-muted-foreground">{item.type}</p>
                  </div>
                </li>
              ))}
            </ul>
          )}
          <Button size="sm" className="self-start" pending={claiming} onClick={() => void claim()}>
            {!claiming && <Gift />} Claim free items
          </Button>
          <p role="status" className="text-[13px] empty:hidden">
            {message}
          </p>
          <p className="text-[13px] text-muted-foreground">
            Free items are also claimed automatically once a day on every running account.
          </p>
        </>
      )}
    </InsightCard>
  );
}

/**
 * What Presence claims, adds or watches on the Steam store. The cards that read
 * the live session remount when it goes live or drops, so they load fresh data.
 */
export function StoreSection({
  account,
  onError,
}: {
  account: Account;
  onError: (message: string) => void;
}): React.JSX.Element {
  const canRedeem = useCan("redeemKeys");
  const live = isLive(account.status);
  const session = live ? "live" : "off";

  return (
    <>
      <TitledSection title="Free games">
        <FreeLicenses account={account} onError={onError} />
      </TitledSection>
      <TitledSection title="Licenses added by Presence">
        <StoreLicensesCard username={account.username} />
      </TitledSection>
      {canRedeem && (
        <TitledSection title="Key activation">
          <KeyRedeemer username={account.username} live={live} />
        </TitledSection>
      )}
      <TitledSection title="Wishlist sales">
        <WishlistCard key={session} username={account.username} />
      </TitledSection>
      <TitledSection title="Points Shop">
        <PointsCard key={session} username={account.username} />
      </TitledSection>
      <TitledSection title="Discovery queue">
        <DiscoveryCard key={session} username={account.username} />
      </TitledSection>
    </>
  );
}
