"use client";

import Image from "next/image";
import { useState } from "react";
import { Backpack, Gamepad2, Gift, RefreshCw, Sparkles, TriangleAlert, Users } from "lucide-react";

import type { Account } from "@/lib/api";
import { formatMoney, formatRelativeTime } from "@/lib/format";
import {
  claimPointsItems,
  estimateNote,
  getFamily,
  getInventory,
  getPoints,
  insightFailureOf,
  type BorrowedApp,
  type FamilyReport,
  type FamilyRole,
  type FreePointsItem,
  type InventoryReport,
} from "@/lib/steam-insights";
import { toast } from "@/lib/toast";
import { cn } from "@/lib/utils";
import { GameCapsule } from "@/components/game-capsule";
import { TileBadge } from "@/components/game-tile";
import { StatStrip } from "@/components/stat-strip";
import { InsightCard, useInsight } from "@/components/steam-insight-card";
import { DiscoveryCard, LevelCard, PrivacyCard } from "@/components/steam-progress-cards";
import { SecurityCard } from "@/components/steam-security-card";
import { WishlistCard } from "@/components/wishlist-card";
import { Button } from "@/components/ui/button";

function ItemImage({ item }: { item: FreePointsItem }): React.JSX.Element {
  const [failed, setFailed] = useState(false);

  if (item.imageUrl === null || failed) {
    return <span aria-hidden className="size-10 shrink-0 rounded-md bg-background" />;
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
    <InsightCard id="steam-points-heading" title="Points Shop" icon={<Sparkles />} load={load}>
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

function fetchedText(fetchedAt: string): string {
  return `Read ${formatRelativeTime(fetchedAt, new Date())}`;
}

function InventoryValueLine({ inventory }: { inventory: InventoryReport }): React.JSX.Element {
  const value = inventory.estimatedValue;
  const note = value ? estimateNote(value) : "No market price yet";
  return (
    <div>
      <p className="text-[13px] text-muted-foreground">Estimated market value</p>
      <p className="text-2xl font-semibold tabular-nums">
        {value ? formatMoney(value.amountCents, value.currency) : "—"}
      </p>
      {note !== null && <p className="text-[13px] text-muted-foreground">{note}.</p>}
      <p className="text-[13px] text-muted-foreground">{fetchedText(inventory.fetchedAt)}</p>
    </div>
  );
}

function InventoryCard({ username }: { username: string }): React.JSX.Element {
  const load = useInsight(username, getInventory);

  return (
    <InsightCard
      id="steam-inventory-heading"
      title="Inventory"
      icon={<Backpack />}
      load={load}
      actions={
        <Button
          size="icon"
          variant="ghost"
          aria-label="Refresh inventory"
          title="Refresh inventory"
          onClick={load.reload}
        >
          <RefreshCw className={cn(load.pending && "motion-safe:animate-spin")} />
        </Button>
      }
    >
      {(inventory) => (
        <>
          <StatStrip
            className="grid-cols-2 sm:grid-cols-3"
            stats={[
              { label: "Trading cards", value: inventory.cards.toLocaleString("en-US") },
              { label: "Foil cards", value: inventory.foilCards.toLocaleString("en-US") },
              { label: "Booster packs", value: inventory.boosterPacks.toLocaleString("en-US") },
              { label: "Gems", value: inventory.gems.toLocaleString("en-US") },
              { label: "Backgrounds", value: inventory.backgrounds.toLocaleString("en-US") },
              { label: "Emoticons", value: inventory.emoticons.toLocaleString("en-US") },
            ]}
          />
          <InventoryValueLine inventory={inventory} />
        </>
      )}
    </InsightCard>
  );
}

const ROLE_TONES: Record<FamilyRole, "lavender" | "peach" | "mint"> = {
  adult: "lavender",
  child: "peach",
  member: "mint",
};

function gameNameOf(account: Account, appId: number): string {
  if (appId === account.appId && account.gameName) {
    return account.gameName;
  }
  return account.emulatedByGame.find((game) => game.appId === appId)?.name ?? `App ${appId}`;
}

function memberNameOf(family: FamilyReport, steamId: string): string {
  return family.members.find((member) => member.steamId === steamId)?.name ?? steamId;
}

function BorrowedWarning({
  account,
  family,
  onPickGames,
}: {
  account: Account;
  family: FamilyReport;
  onPickGames: () => void;
}): React.JSX.Element {
  return (
    <div className="flex flex-col gap-2.5 rounded-lg border border-peach/40 bg-secondary p-3">
      <p className="flex items-start gap-2 text-[13px] font-semibold">
        <TriangleAlert className="mt-px size-3.5 shrink-0" aria-hidden />
        Idling a borrowed game blocks its owner from playing it.
      </p>
      <ul className="flex flex-col gap-2">
        {family.borrowedIdledApps.map((app: BorrowedApp) => (
          <li key={app.appId} className="flex items-center gap-3">
            <GameCapsule appId={app.appId} className="h-[27px] w-[72px]" />
            <span className="min-w-0 truncate text-[13px]">
              {gameNameOf(account, app.appId)}
              <span className="text-muted-foreground">
                {" "}
                · from {memberNameOf(family, app.ownerSteamId)}
              </span>
            </span>
          </li>
        ))}
      </ul>
      <Button size="sm" variant="outline" className="self-start" onClick={onPickGames}>
        <Gamepad2 /> Pick other games
      </Button>
    </div>
  );
}

function FamilyCard({
  account,
  onPickGames,
}: {
  account: Account;
  onPickGames: () => void;
}): React.JSX.Element {
  const load = useInsight(account.username, getFamily);

  return (
    <InsightCard id="steam-family-heading" title="Family" icon={<Users />} load={load}>
      {(family) => (
        <>
          {family.borrowedIdledApps.length > 0 && (
            <BorrowedWarning account={account} family={family} onPickGames={onPickGames} />
          )}
          {family.inFamily ? (
            <>
              <p className="flex items-baseline justify-between gap-3">
                <span className="truncate text-sm font-semibold">
                  {family.name ?? "Steam Family"}
                </span>
                <span className="shrink-0 text-[13px] text-muted-foreground tabular-nums">
                  {family.sharedAppCount.toLocaleString("en-US")} shared games
                </span>
              </p>
              <ul aria-label="Family members">
                {family.members.map((member) => (
                  <li
                    key={member.steamId}
                    className="flex items-center justify-between gap-3 border-b border-divider py-2 last:border-b-0"
                  >
                    <span className="min-w-0 truncate text-sm">
                      {member.name ?? member.steamId}
                    </span>
                    <TileBadge tone={ROLE_TONES[member.role]}>{member.role}</TileBadge>
                  </li>
                ))}
              </ul>
            </>
          ) : (
            <p className="text-[13px] text-muted-foreground">Not in a Steam Family.</p>
          )}
        </>
      )}
    </InsightCard>
  );
}

/**
 * What the live Steam session knows about the account. Mounted only while the
 * tab is open, so each card loads its data then, and fails on its own.
 */
export function SteamTab({
  account,
  onPickGames,
}: {
  account: Account;
  onPickGames: () => void;
}): React.JSX.Element {
  return (
    <div className="grid gap-4 lg:grid-cols-2 lg:items-start">
      <SecurityCard username={account.username} />
      <PointsCard username={account.username} />
      <InventoryCard username={account.username} />
      <FamilyCard account={account} onPickGames={onPickGames} />
      <WishlistCard username={account.username} />
      <LevelCard username={account.username} />
      <PrivacyCard username={account.username} />
      <DiscoveryCard username={account.username} />
    </div>
  );
}
