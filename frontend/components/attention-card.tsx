"use client";

import Link from "next/link";
import { HeartPulse, Play, QrCode } from "lucide-react";

import type { Account, Webhook } from "@/lib/api";
import { tokenLabel } from "@/lib/account-row";
import { attentionFix, needsAttention } from "@/lib/dashboard-summary";
import { deliveryLabel, integrationHref, serviceOf } from "@/lib/integrations";
import { IntegrationIcon } from "@/components/integration-icons";
import { tokenHint } from "@/components/token-pill";
import { PlayerAvatar } from "@/components/player-avatar";
import { Button, buttonVariants } from "@/components/ui/button";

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

/** Null for a role that cannot take the action; the row then offers the Health tab. */
interface Fixes {
  onRelink: ((account: Account) => void) | null;
  onRestart: ((account: Account) => void) | null;
}

/** One button per row: what fixes it, or where to look. */
function FixButton({ account, fixes }: { account: Account; fixes: Fixes }): React.JSX.Element {
  const fix = attentionFix(account);
  const { onRelink, onRestart } = fixes;
  if (fix === "relink" && onRelink) {
    return (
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
    );
  }
  if (fix === "restart" && onRestart) {
    return (
      <Button
        size="sm"
        variant="ghost"
        className="shrink-0"
        aria-label={`Start ${account.username} again`}
        onClick={() => {
          onRestart(account);
        }}
      >
        <Play /> Start again
      </Button>
    );
  }
  return (
    <Link
      href={`/accounts/${encodeURIComponent(account.username)}?tab=health`}
      aria-label={`Open the health of ${account.username}`}
      className={buttonVariants({ size: "sm", variant: "ghost", className: "shrink-0" })}
    >
      <HeartPulse /> Health
    </Link>
  );
}

function FlaggedAccount({ account, fixes }: { account: Account; fixes: Fixes }): React.JSX.Element {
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
      <FixButton account={account} fixes={fixes} />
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
  fixes,
}: {
  accounts: Account[];
  /** Failing integrations only; empty for a role that cannot see them. */
  integrations: readonly Webhook[];
  fixes: Fixes;
}): React.JSX.Element | null {
  const flagged = accounts.filter(needsAttention);
  const now = new Date();

  if (flagged.length === 0 && integrations.length === 0) {
    return null;
  }

  return (
    <ul id="attention" aria-label="Needs attention" className="max-w-[760px] scroll-mt-24">
      {flagged.map((account) => (
        <FlaggedAccount key={account.username} account={account} fixes={fixes} />
      ))}
      {integrations.map((integration) => (
        <FailingIntegration key={integration.id} integration={integration} now={now} />
      ))}
    </ul>
  );
}
