"use client";

import type { Account } from "@/lib/api";
import { todayMinutes, tileFacts } from "@/lib/account-summary";
import { formatHours } from "@/lib/format";
import { usePlayerCounts } from "@/lib/use-player-counts";
import { accountTransitionName } from "@/lib/view-transition";
import { sortAccounts } from "@/components/accounts-table";
import { GameCapsule } from "@/components/game-capsule";
import { ArtBadge, GameTile, Shelf } from "@/components/game-tile";
import { useUpdatedGames } from "@/components/news-dialog";
import { PlayerAvatar } from "@/components/player-avatar";

function accountHref(account: Account): string {
  return `/accounts/${encodeURIComponent(account.username)}`;
}

function displayName(account: Account): string {
  return account.personaName ?? account.username;
}

/** Who plays and today's hours; the hours tick only when their shown value changes. */
function LiveChip({ account, now }: { account: Account; now: Date }): React.JSX.Element {
  const today = formatHours(todayMinutes(account, now));
  return (
    <>
      <PlayerAvatar
        username={account.username}
        name={account.personaName}
        className="size-5 shrink-0 text-[10px]"
      />
      <span className="truncate">
        {displayName(account)} ·{" "}
        <span key={today} className="inline-block animate-tick tabular-nums">
          {today}
        </span>{" "}
        today
      </span>
    </>
  );
}

/** In-game accounts as live tiles over their game's art, sharing the row's width. */
export function NowPlayingShelf({ accounts }: { accounts: Account[] }): React.JSX.Element {
  const live = sortAccounts(accounts).filter((account) => account.status === "InGame");
  const now = new Date();
  const updated = useUpdatedGames(now.getTime());
  const players = usePlayerCounts(live.map((account) => account.appId));

  return (
    <Shelf id="now-playing-heading" title="Now playing">
      {live.length === 0 ? (
        <p className="text-muted-foreground">
          Nothing is running. Start an account from its page or from Accounts.
        </p>
      ) : (
        <div className="shelf-row">
          {live.map((account, index) => (
            <GameTile
              key={account.username}
              index={index}
              href={accountHref(account)}
              transitionName={accountTransitionName(account.username)}
              live
              art={<GameCapsule key={account.appId} appId={account.appId} variant="hero" />}
              chip={<LiveChip account={account} now={now} />}
              name={account.gameName ?? `App ${account.appId}`}
              caption={tileFacts(account, players.get(account.appId)).join(" · ")}
              badge={
                updated.has(account.appId) ? (
                  <ArtBadge title="Patched in the last 7 days">Updated</ArtBadge>
                ) : undefined
              }
            />
          ))}
        </div>
      )}
    </Shelf>
  );
}
