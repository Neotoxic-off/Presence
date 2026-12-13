"use client";

import { Heart } from "lucide-react";

import { formatRelativeTime } from "@/lib/format";
import { discountLabel, getWishlist } from "@/lib/insights-plus";
import { GameCapsule } from "@/components/game-capsule";
import { TileBadge } from "@/components/game-tile";
import { InsightCard, useInsight } from "@/components/steam-insight-card";

/** The account's wishlisted games on sale, in its own store region and currency. */
export function WishlistCard({ username }: { username: string }): React.JSX.Element {
  const load = useInsight(username, getWishlist);

  return (
    <InsightCard id="steam-wishlist-heading" title="Wishlist sales" icon={<Heart />} load={load}>
      {(wishlist) => (
        <>
          {wishlist.onSale.length === 0 ? (
            <p className="text-[13px] text-muted-foreground">
              No wishlisted game on sale right now.
            </p>
          ) : (
            <ul aria-label="Wishlisted games on sale">
              {wishlist.onSale.map((game) => (
                <li
                  key={game.appId}
                  className="flex items-center gap-3 border-b border-divider py-2 last:border-b-0"
                >
                  <GameCapsule appId={game.appId} className="h-[27px] w-[72px]" />
                  <span className="min-w-0 flex-1 truncate text-sm">{game.name}</span>
                  {game.finalPrice !== null && (
                    <span className="shrink-0 text-[13px] tabular-nums">
                      {game.originalPrice !== null && (
                        <s className="mr-1.5 text-muted-foreground">{game.originalPrice}</s>
                      )}
                      {game.finalPrice}
                    </span>
                  )}
                  <TileBadge tone={game.isFree ? "live" : "mint"}>{discountLabel(game)}</TileBadge>
                </li>
              ))}
            </ul>
          )}
          <p className="text-[13px] text-muted-foreground">
            {wishlist.wishlistCount.toLocaleString("en-US")} wishlisted · read{" "}
            {formatRelativeTime(wishlist.readAt, new Date())}. New sales ring the bell.
          </p>
        </>
      )}
    </InsightCard>
  );
}
