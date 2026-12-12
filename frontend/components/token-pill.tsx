"use client";

import { KeyRound, ShieldAlert, ShieldX } from "lucide-react";

import type { Account } from "@/lib/api";
import { tokenLabel } from "@/lib/account-row";
import { Pill } from "@/components/ui/pill";

/** Days left before the stored refresh token dies, null when unknown. */
function daysLeft(expiresAt: number | null): number | null {
  if (expiresAt === null) {
    return null;
  }
  return (expiresAt * 1000 - Date.now()) / 86_400_000;
}

/** The token's state in words, as of now. */
function label(account: Account): string {
  return tokenLabel(account.tokenState, account.tokenExpiresAt, Date.now());
}

const RELINK_HINT = "Re-link with QR from the account's … menu on Accounts.";

/**
 * Why the account is about to stop working, and what to do about it. The
 * refresh token from the QR sign-in is the only way an account logs on, so an
 * expiring one is the difference between "running" and "silently dead".
 */
export function tokenHint(account: Account): string {
  return account.tokenState === "ok"
    ? "The token from the QR sign-in is valid."
    : `${label(account)}. ${RELINK_HINT}`;
}

interface TokenPillProps {
  account: Account;
  /** Healthy tokens are noise on a dashboard; set to show them anyway. */
  showHealthy?: boolean;
  className?: string;
}

export function TokenPill({
  account,
  showHealthy = false,
  className,
}: TokenPillProps): React.JSX.Element | null {
  const { tokenState, tokenExpiresAt } = account;

  if (tokenState === "ok" && !showHealthy) {
    return null;
  }

  const tone = tokenState === "expired" || tokenState === "missing" ? "warning" : "muted";
  const icon =
    tokenState === "expired" ? (
      <ShieldX />
    ) : tokenState === "missing" ? (
      <ShieldAlert />
    ) : (
      <KeyRound />
    );

  return (
    <Pill
      tone={tokenState === "ok" ? "muted" : tone}
      icon={icon}
      title={tokenHint(account)}
      className={className}
    >
      {tokenState === "ok"
        ? `Token ok${tokenExpiresAt ? ` · ${Math.round(daysLeft(tokenExpiresAt) ?? 0)} d` : ""}`
        : label(account)}
    </Pill>
  );
}
