"use client";

import type { Account } from "@/lib/api";
import { dropsLeft, goalPercent, todayMinutes } from "@/lib/account-summary";
import { formatHours } from "@/lib/format";
import { formatPlayers } from "@/lib/steam-progress";
import { usePlayerCounts } from "@/lib/use-player-counts";
import { accountTransitionName } from "@/lib/view-transition";
import { sortAccounts } from "@/components/accounts-table";
import { GameCapsule } from "@/components/game-capsule";
import { GameTile, Shelf, TileBadge } from "@/components/game-tile";
import { useUpdatedGames } from "@/components/news-dialog";

function accountHref(account: Account): string {
  return `/accounts/${encodeURIComponent(account.username)}`;
}

function displayName(account: Account): string {
  return account.personaName ?? account.username;
}

/** The facts under the lead tile: how far along it is. */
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

/** Who plays and today's hours; the hours tick only when their shown value changes. */
function LiveChip({ account, now }: { account: Account; now: Date }): React.JSX.Element {
  const today = formatHours(todayMinutes(account, now));
  return (
    <>
      {displayName(account)} ·{" "}
      <span key={today} className="inline-block animate-tick tabular-nums">
        {today}
      </span>{" "}
      today
    </>
  );
}

/** The lead tile's facts, then how many people play the game right now, when known. */
function tileCaption(facts: string[], players: number | undefined): string | undefined {
  const parts = players === undefined ? facts : [...facts, formatPlayers(players)];
  return parts.length === 0 ? undefined : parts.join(" · ");
}

/** In-game accounts as live tiles over their game's art, the first one larger. */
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
        <div className="shelf-row items-start">
          {live.map((account, index) => (
            <GameTile
              key={account.username}
              index={index}
              href={accountHref(account)}
              transitionName={accountTransitionName(account.username)}
              size={index === 0 ? "large" : "medium"}
              live
              art={<GameCapsule key={account.appId} appId={account.appId} variant="hero" />}
              chip={<LiveChip account={account} now={now} />}
              name={account.gameName ?? `App ${account.appId}`}
              caption={tileCaption(
                index === 0 ? leadFacts(account) : [],
                players.get(account.appId),
              )}
              badge={
                updated.has(account.appId) && (
                  <TileBadge tone="lavender" title="Patched in the last 7 days">
                    Updated
                  </TileBadge>
                )
              }
            />
          ))}
        </div>
      )}
    </Shelf>
  );
}
