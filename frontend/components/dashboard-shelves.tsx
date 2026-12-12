"use client";

import Link from "next/link";
import { Plus } from "lucide-react";

import type { Account } from "@/lib/api";
import { dropsLeft, goalPercent, todayMinutes } from "@/lib/account-summary";
import { formatHours } from "@/lib/format";
import { cn } from "@/lib/utils";
import { sortAccounts } from "@/components/accounts-table";
import { GameCapsule } from "@/components/game-capsule";
import { GameTile, Shelf } from "@/components/game-tile";
import { PlayerAvatar } from "@/components/player-avatar";
import { StatusCaption, statusRingClass } from "@/components/status-label";

function accountHref(account: Account): string {
  return `/accounts/${encodeURIComponent(account.username)}`;
}

function displayName(account: Account): string {
  return account.personaName ?? account.username;
}

/** The facts under the lead tile: what it plays and how far along it is. */
function leadFacts(account: Account): string[] {
  const facts = [`${formatHours(account.emulatedMinutes)} emulated`];
  const goal = goalPercent(account);
  if (goal !== null) {
    facts.push(`${goal.toFixed(0)} % of ${account.goalHours} h goal`);
  }
  const drops = account.farmCards ? dropsLeft(account) : null;
  if (drops !== null && drops > 0) {
    facts.push(drops === 1 ? "1 card drop left" : `${drops} card drops left`);
  }
  if (account.achievements) {
    facts.push(`${account.achievements.unlocked} / ${account.achievements.total} achievements`);
  }
  return facts;
}

/** In-game accounts as live tiles over their game's art, the first one larger. */
export function NowPlayingShelf({ accounts }: { accounts: Account[] }): React.JSX.Element {
  const live = sortAccounts(accounts).filter((account) => account.status === "InGame");
  const lead = live[0];
  const now = new Date();

  return (
    <Shelf id="now-playing-heading" title="Now playing">
      {lead === undefined ? (
        <p className="text-muted-foreground">
          Nothing is running. Start an account from its page or from Manage.
        </p>
      ) : (
        <>
          <div className="shelf-row items-end">
            {live.map((account, index) => (
              <GameTile
                key={account.username}
                href={accountHref(account)}
                size={index === 0 ? "large" : "medium"}
                live
                art={<GameCapsule key={account.appId} appId={account.appId} variant="hero" />}
                chip={`${displayName(account)} · ${formatHours(todayMinutes(account, now))} today`}
                name={account.gameName ?? `App ${account.appId}`}
              />
            ))}
          </div>
          <p className="text-lg">
            <b className="font-semibold">{lead.gameName ?? `App ${lead.appId}`}</b>{" "}
            <span className="text-muted-foreground">· {leadFacts(lead).join(" · ")}</span>
          </p>
        </>
      )}
    </Shelf>
  );
}

const RING = "grid size-[76px] place-items-center rounded-full p-1 sm:size-[92px]";
const ITEM = "flex w-[96px] shrink-0 flex-col items-center gap-2 text-center sm:w-[110px]";

function AccountBubble({ account }: { account: Account }): React.JSX.Element {
  return (
    <Link href={accountHref(account)} className={cn(ITEM, "group rounded-tile")}>
      <span
        className={cn(
          RING,
          statusRingClass(account.status),
          "motion-safe:transition-transform motion-safe:group-hover:scale-105",
        )}
      >
        <PlayerAvatar
          username={account.username}
          name={account.personaName}
          className="size-full border-4 border-background text-2xl"
        />
      </span>
      <span className="w-full leading-tight">
        <span className="block truncate font-semibold">{displayName(account)}</span>
        <span className="text-[13px]">
          <StatusCaption status={account.status} />
        </span>
      </span>
    </Link>
  );
}

/** Every account as a round avatar ringed in its state's colour, then a QR add button. */
export function AccountsShelf({
  accounts,
  onScan,
}: {
  accounts: Account[];
  onScan: () => void;
}): React.JSX.Element {
  return (
    <Shelf id="accounts-shelf-heading" title="Accounts">
      <div className="shelf-row items-start gap-4 sm:gap-6">
        {sortAccounts(accounts).map((account) => (
          <AccountBubble key={account.username} account={account} />
        ))}
        <button type="button" onClick={onScan} className={cn(ITEM, "group rounded-tile")}>
          <span
            className={cn(
              RING,
              "border-2 border-dashed border-input text-lavender motion-safe:transition-transform motion-safe:group-hover:scale-105",
            )}
          >
            <Plus aria-hidden className="size-9" />
          </span>
          <span className="font-semibold text-lavender">
            Scan QR<span className="sr-only"> to add an account</span>
          </span>
        </button>
      </div>
    </Shelf>
  );
}
