"use client";

import Link from "next/link";
import { ShieldCheck, TriangleAlert } from "lucide-react";

import type { Account } from "@/lib/api";
import { needsAttention, tokenHint } from "@/components/token-pill";
import { PlayerAvatar } from "@/components/player-avatar";

/** Why this account is on the list — the worst reason wins. */
function reason(account: Account): string {
  if (account.tokenState === "expired") {
    return "Refresh token expired — can't log on";
  }
  if (account.tokenState === "missing") {
    return "No token stored — can't log on";
  }
  if (account.tokenState === "expiring") {
    return account.tokenExpiresAt
      ? `Token expires ${new Date(account.tokenExpiresAt * 1000).toLocaleDateString()}`
      : "Token expires soon";
  }
  if (account.status === "Error") {
    return account.lastError ?? "Worker in error";
  }
  return "Family View on — parental controls limit this account";
}

function AllHealthy(): React.JSX.Element {
  return (
    <p className="flex items-center gap-2 rounded-lg border border-border bg-card px-3.5 py-2.5 text-[13px] text-muted-foreground">
      <ShieldCheck className="size-3.5 shrink-0" aria-hidden />
      All accounts healthy
    </p>
  );
}

function FlaggedAccount({ account }: { account: Account }): React.JSX.Element {
  return (
    <li className="flex items-center gap-4 border-b border-divider px-3.5 py-2 text-[13px] last:border-b-0">
      <span className="flex w-[150px] shrink-0 items-center gap-2 sm:w-[170px]">
        <PlayerAvatar
          username={account.username}
          name={account.personaName}
          className="size-5 shrink-0"
        />
        <Link
          href={`/accounts/${encodeURIComponent(account.username)}`}
          className="min-w-0 truncate font-medium hover:underline"
        >
          {account.personaName ?? account.username}
        </Link>
      </span>
      <span className="min-w-0 truncate text-muted-foreground" title={tokenHint(account)}>
        {reason(account)}
      </span>
    </li>
  );
}

/**
 * Accounts that will stop working without a human: dead or dying tokens,
 * workers left in error and Family View locks. One quiet line when everything is healthy.
 */
export function AttentionCard({ accounts }: { accounts: Account[] }): React.JSX.Element {
  const flagged = accounts.filter(needsAttention);

  if (flagged.length === 0) {
    return <AllHealthy />;
  }

  return (
    <section
      aria-labelledby="attention-heading"
      className="rounded-lg border border-border bg-card"
    >
      <h2
        id="attention-heading"
        className="flex items-center gap-2 border-b border-divider px-3.5 py-2.5 text-sm font-semibold"
      >
        <TriangleAlert className="size-3.5" aria-hidden />
        Needs attention
        <span className="font-normal text-muted-foreground">{flagged.length}</span>
      </h2>
      <ul>
        {flagged.map((account) => (
          <FlaggedAccount key={account.username} account={account} />
        ))}
      </ul>
    </section>
  );
}
