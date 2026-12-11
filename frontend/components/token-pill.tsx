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

/**
 * Why the account is about to stop working, and what to do about it. A stored
 * refresh token is what keeps an account logging on without a password, so an
 * expiring one is the difference between "running" and "silently dead".
 */
export function tokenHint(account: Account): string {
  if (account.tokenState === "missing") {
    return account.hasPassword
      ? "No token stored yet — the next start logs on with the password."
      : "No token and no password stored — set a password (and Steam Guard) to log on.";
  }
  const canReauth = account.hasPassword && account.hasSharedSecret;
  return canReauth
    ? "Password + shared secret are stored, so re-auth happens on its own."
    : "Add a password and a shared secret so re-auth can happen without you.";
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
  // A brand-new account has no token by design; only flag it once it can't
  // log on at all (no password either).
  if (tokenState === "missing" && account.hasPassword) {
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

/** True when the account needs a human: dead token, or no way to log on. */
export function needsAttention(account: Account): boolean {
  return (
    account.status === "Error" ||
    account.tokenState === "expired" ||
    account.tokenState === "expiring" ||
    (account.tokenState === "missing" && !account.hasPassword)
  );
}
