"use client";

import { useEffect, useState } from "react";

import { listVisitorAccounts, type VisitorAccount } from "@/lib/api";
import { todayMinutes } from "@/lib/account-summary";
import { formatHours } from "@/lib/format";
import { greeting } from "@/lib/greeting";
import { ErrorBanner } from "@/components/error-banner";
import { GameCapsule } from "@/components/game-capsule";
import { PlayerAvatar } from "@/components/player-avatar";
import { PAGE_CONTAINER, SiteHeader } from "@/components/site-header";
import { StatusLabel } from "@/components/status-label";

/** Matches the stream's pace closely enough for a read-only view, without its full-account payload. */
const REFRESH_MS = 30_000;

function messageOf(err: unknown): string {
  return err instanceof Error ? err.message : "Request failed";
}

function Stat({ label, value }: { label: string; value: string }): React.JSX.Element {
  return (
    <div className="flex flex-col gap-0.5">
      <dt className="text-xs text-muted-foreground">{label}</dt>
      <dd className="text-lg font-bold tabular-nums">{value}</dd>
    </div>
  );
}

function AccountCard({
  account,
  index,
}: {
  account: VisitorAccount;
  index: number;
}): React.JSX.Element {
  const name = account.personaName ?? account.username;
  const hours = account.steamPlaytimeMinutes ?? account.emulatedMinutes;
  const achievements = account.achievements;

  return (
    <li
      className="animate-rise flex flex-col overflow-hidden rounded-tile border border-border bg-card shadow-surface"
      style={{ "--i": index }}
    >
      <GameCapsule
        appId={account.appId}
        className="aspect-[460/215] w-full"
        {...(account.gameName ? { fallbackLabel: account.gameName } : {})}
      />
      <div className="flex flex-col gap-4 p-5">
        <dl className="grid grid-cols-3 gap-3">
          <Stat label="Today" value={formatHours(todayMinutes(account, new Date()))} />
          <Stat label="Hours" value={formatHours(hours)} />
          <Stat
            label="Achievements"
            value={
              achievements
                ? `${String(achievements.unlocked)} / ${String(achievements.total)}`
                : "–"
            }
          />
        </dl>
        <div className="flex items-center gap-3 border-t border-divider pt-4">
          <PlayerAvatar
            username={account.username}
            name={account.personaName}
            className="size-10"
          />
          <div className="min-w-0">
            <p className="truncate font-bold">{name}</p>
            <StatusLabel status={account.status} />
          </div>
        </div>
        <p className="truncate text-muted-foreground">
          {account.gameName ? (
            <>
              Playing <span className="text-foreground">{account.gameName}</span>
            </>
          ) : (
            "No game picked yet"
          )}
        </p>
      </div>
    </li>
  );
}

/** What a visitor sees: the accounts linked to them, read-only, without the fleet's controls. */
export function VisitorDashboard(): React.JSX.Element {
  const [accounts, setAccounts] = useState<VisitorAccount[] | null>(null);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    let cancelled = false;
    function load(): void {
      listVisitorAccounts().then(
        (list) => {
          if (cancelled) return;
          setAccounts(list);
          setError(null);
        },
        (err: unknown) => {
          if (!cancelled) setError(messageOf(err));
        },
      );
    }
    load();
    const timer = window.setInterval(load, REFRESH_MS);
    return (): void => {
      cancelled = true;
      window.clearInterval(timer);
    };
  }, []);

  return (
    <div className="min-h-dvh">
      <SiteHeader accountCount={null} />
      <main className={`${PAGE_CONTAINER} flex flex-col gap-8 pt-6 pb-16`}>
        <h1 className="text-[40px] leading-[1.05] font-extrabold tracking-[-0.02em] text-balance sm:text-[56px]">
          {greeting(new Date())}
          <br />
          <span className="text-muted-foreground">Your accounts</span>
        </h1>
        <ErrorBanner message={error} />
        {accounts === null ? (
          !error && (
            <div aria-hidden className="h-72 rounded-tile bg-card motion-safe:animate-pulse" />
          )
        ) : accounts.length === 0 ? (
          <p className="rounded-lg border border-border bg-card px-4 py-8 text-center text-muted-foreground">
            No Steam account is linked to you yet. Ask an admin to add yours.
          </p>
        ) : (
          <ul className="grid gap-6 [grid-template-columns:repeat(auto-fill,minmax(300px,1fr))]">
            {accounts.map((account, index) => (
              <AccountCard key={account.username} account={account} index={index} />
            ))}
          </ul>
        )}
      </main>
    </div>
  );
}
