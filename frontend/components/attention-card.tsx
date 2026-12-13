"use client";

import Link from "next/link";
import { QrCode } from "lucide-react";

import type { Account, Webhook } from "@/lib/api";
import { tokenLabel } from "@/lib/account-row";
import { relinkReason } from "@/lib/account-tools";
import { needsAttention } from "@/lib/dashboard-summary";
import { deliveryLabel, integrationHref, serviceOf } from "@/lib/integrations";
import { IntegrationIcon } from "@/components/integration-icons";
import { tokenHint } from "@/components/token-pill";
import { PlayerAvatar } from "@/components/player-avatar";
import { Button } from "@/components/ui/button";

const ROW = "flex min-h-11 items-center gap-4 border-b border-divider py-2 text-sm last:border-b-0";
const NAME = "flex w-[150px] shrink-0 items-center gap-2.5 sm:w-[190px]";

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
      ? tokenLabel(account.tokenState, account.tokenExpiresAt, Date.now())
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
    <li className={ROW}>
      <span className={NAME}>
        <PlayerAvatar
          username={account.username}
          name={account.personaName}
          className="size-6 shrink-0"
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

function FailingIntegration({
  integration,
  now,
}: {
  integration: Webhook;
  now: Date;
}): React.JSX.Element {
  return (
    <li className={ROW}>
      <span className={NAME}>
        <span className="grid size-6 shrink-0 place-items-center rounded-full bg-secondary">
          <IntegrationIcon kind={integration.kind} className="size-3.5" />
        </span>
        <Link
          href={integrationHref(integration.id)}
          className="min-w-0 truncate font-medium hover:underline"
        >
          {integration.name}
        </Link>
      </span>
      <span className="min-w-0 flex-1 truncate text-muted-foreground">
        {serviceOf(integration.kind).label} integration ·{" "}
        <span className="text-destructive">
          {deliveryLabel(integration.lastDelivery, now).text}
        </span>
      </span>
    </li>
  );
}

/**
 * What will stop working without a human: dead or dying tokens, workers left
 * in error, Family View locks and integrations whose last post failed. A plain
 * list under the headline, which already says how many; nothing when all is well.
 */
export function AttentionList({
  accounts,
  integrations,
  onRelink,
}: {
  accounts: Account[];
  /** Failing integrations only; empty for a role that cannot see them. */
  integrations: readonly Webhook[];
  /** Null for a role that cannot re-link. */
  onRelink: ((account: Account) => void) | null;
}): React.JSX.Element | null {
  const flagged = accounts.filter(needsAttention);
  const now = new Date();

  if (flagged.length === 0 && integrations.length === 0) {
    return null;
  }

  return (
    <ul id="attention" aria-label="Needs attention" className="max-w-[760px] scroll-mt-24">
      {flagged.map((account) => (
        <FlaggedAccount key={account.username} account={account} onRelink={onRelink} />
      ))}
      {integrations.map((integration) => (
        <FailingIntegration key={integration.id} integration={integration} now={now} />
      ))}
    </ul>
  );
}
