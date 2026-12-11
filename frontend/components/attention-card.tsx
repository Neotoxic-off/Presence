"use client";

import Link from "next/link";
import { ShieldCheck, TriangleAlert } from "lucide-react";

import type { Account } from "@/lib/api";
import { needsAttention, tokenHint } from "@/components/token-pill";
import { PlayerAvatar } from "@/components/player-avatar";
import { Card, CardContent } from "@/components/ui/card";

/** Why this account is on the list — the worst reason wins. */
function reason(account: Account): string {
  if (account.tokenState === "expired") {
    return "Refresh token expired — can't log on";
  }
  if (account.tokenState === "missing") {
    return "No token and no password stored";
  }
  if (account.tokenState === "expiring") {
    return account.tokenExpiresAt
      ? `Token expires ${new Date(account.tokenExpiresAt * 1000).toLocaleDateString()}`
      : "Token expires soon";
  }
  return account.lastError ?? "Worker in error";
}

function AllHealthy(): React.JSX.Element {
  return (
    <Card className="rise-in">
      <CardContent className="flex items-center gap-3 p-4 sm:p-5">
        <ShieldCheck className="size-4 shrink-0 text-success" />
        <div>
          <p className="text-[11px] font-medium uppercase tracking-[0.2em] text-muted-foreground">
            Needs attention
          </p>
          <p className="mt-0.5 text-sm">All accounts healthy</p>
        </div>
      </CardContent>
    </Card>
  );
}

function FlaggedAccount({ account }: { account: Account }): React.JSX.Element {
  return (
    <li className="flex items-center gap-2.5">
      <PlayerAvatar
        username={account.username}
        name={account.personaName}
        className="size-7 shrink-0"
      />
      <div className="min-w-0 flex-1">
        <Link
          href={`/accounts/${encodeURIComponent(account.username)}`}
          className="block truncate text-sm font-medium hover:text-primary hover:underline"
        >
          {account.personaName ?? account.username}
        </Link>
        <p className="truncate text-xs text-muted-foreground" title={tokenHint(account)}>
          {reason(account)}
        </p>
      </div>
    </li>
  );
}

/**
 * Accounts that will stop working without a human: dead or dying tokens and
 * workers left in error. Reassuring green card when everything is healthy.
 */
export function AttentionCard({ accounts }: { accounts: Account[] }): React.JSX.Element {
  const flagged = accounts.filter(needsAttention);

  if (flagged.length === 0) {
    return <AllHealthy />;
  }

  return (
    <Card className="rise-in border-warning/40">
      <CardContent className="space-y-3 p-4 sm:p-5">
        <p className="flex items-center gap-1.5 text-[11px] font-medium uppercase tracking-[0.2em] text-warning">
          <TriangleAlert className="size-3.5" /> Needs attention · {flagged.length}
        </p>
        <ul className="space-y-2">
          {flagged.map((account) => (
            <FlaggedAccount key={account.username} account={account} />
          ))}
        </ul>
      </CardContent>
    </Card>
  );
}
