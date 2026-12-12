"use client";

import { KeyRound, ShieldAlert, ShieldX } from "lucide-react";

import type { Account, TokenState } from "@/lib/api";
import { Pill } from "@/components/ui/pill";

/** Days left before the stored refresh token dies, null when unknown. */
function daysLeft(expiresAt: number | null): number | null {
  if (expiresAt === null) {
    return null;
  }
  return (expiresAt * 1000 - Date.now()) / 86_400_000;
}

function label(state: TokenState, expiresAt: number | null): string {
  const days = daysLeft(expiresAt);

  if (state === "expired") {
    return "Token expired";
  }
  if (state === "missing") {
    return "No token";
  }
  return days === null ? "Token expiring" : `Token: ${Math.max(0, Math.round(days))} d left`;
}

const RELINK_HINT = "Re-link with QR from the account's … menu on Manage.";

/**
 * Why the account is about to stop working, and what to do about it. The
 * refresh token from the QR sign-in is the only way an account logs on, so an
 * expiring one is the difference between "running" and "silently dead".
 */
export function tokenHint(account: Account): string {
  return account.tokenState === "ok"
    ? "The token from the QR sign-in is valid."
    : `${label(account.tokenState, account.tokenExpiresAt)}. ${RELINK_HINT}`;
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
        : label(tokenState, tokenExpiresAt)}
    </Pill>
  );
}

/** True when the account needs a human: dead token, no way to log on, or Family View locking it. */
export function needsAttention(account: Account): boolean {
  return (
    account.status === "Error" || account.tokenState !== "ok" || account.health?.familyView === true
  );
}
