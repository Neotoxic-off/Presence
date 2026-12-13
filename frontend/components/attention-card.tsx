"use client";

import Link from "next/link";
import { QrCode, TriangleAlert } from "lucide-react";

import type { Account } from "@/lib/api";
import { relinkReason } from "@/lib/account-tools";
import { needsAttention } from "@/lib/dashboard-summary";
import { tokenHint } from "@/components/token-pill";
import { PlayerAvatar } from "@/components/player-avatar";
import { Button } from "@/components/ui/button";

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

function FlaggedAccount({
  account,
  onRelink,
}: {
  account: Account;
  onRelink: ((account: Account) => void) | null;
}): React.JSX.Element {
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
      <span className="min-w-0 flex-1 truncate text-muted-foreground" title={tokenHint(account)}>
        {reason(account)}
      </span>
      {onRelink && relinkReason(account) !== null && (
        <Button
          size="sm"
          variant="ghost"
          className="shrink-0"
          aria-label={`Re-link ${account.username} with a QR code`}
          onClick={() => {
            onRelink(account);
          }}
        >
          <QrCode /> Re-link
        </Button>
      )}
    </li>
  );
}

/**
 * Accounts that will stop working without a human: dead or dying tokens,
 * workers left in error and Family View locks. Nothing at all when every account is healthy.
 */
export function AttentionCard({
  accounts,
  onRelink,
}: {
  accounts: Account[];
  /** Null for a role that cannot re-link. */
  onRelink: ((account: Account) => void) | null;
}): React.JSX.Element | null {
  const flagged = accounts.filter(needsAttention);

  if (flagged.length === 0) {
    return null;
  }

  return (
    <section
      id="attention"
      aria-labelledby="attention-heading"
      className="scroll-mt-24 rounded-lg border border-border bg-card shadow-surface"
    >
      <h2
        id="attention-heading"
        className="flex items-center gap-2 border-b border-divider px-3.5 py-2.5 text-sm font-semibold"
      >
        <TriangleAlert className="size-3.5" aria-hidden />
        Needs attention
        <span className="font-normal text-muted-foreground tabular-nums">{flagged.length}</span>
      </h2>
      <ul>
        {flagged.map((account) => (
          <FlaggedAccount key={account.username} account={account} onRelink={onRelink} />
        ))}
      </ul>
    </section>
  );
}
