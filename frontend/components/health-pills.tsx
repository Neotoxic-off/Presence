"use client";

import { Lock, ShieldX, Wallet } from "lucide-react";

import type { AccountHealth } from "@/lib/api";
import { Pill } from "@/components/ui/pill";

/**
 * What the Steam session reports about the account's standing. Only the wallet
 * shows when all is well; a VAC ban or a limited account is a warning.
 */
export function HealthPills({
  health,
}: {
  health: AccountHealth | null;
}): React.JSX.Element | null {
  if (!health) {
    return null;
  }

  const bans = health.vacBannedApps ?? [];

  return (
    <>
      {health.walletCents !== null && (
        <Pill icon={<Wallet />} title="Steam wallet balance" className="tabular-nums">
          {`${(health.walletCents / 100).toFixed(2)} ${health.walletCurrency ?? ""}`.trim()}
        </Pill>
      )}
      {bans.length > 0 && (
        <Pill tone="warning" icon={<ShieldX />} title={`VAC banned on app ${bans.join(", ")}`}>
          {bans.length === 1 ? "VAC ban" : `VAC bans ×${bans.length}`}
        </Pill>
      )}
      {health.isLimited === true && (
        <Pill
          tone="warning"
          icon={<Lock />}
          title="Limited account: no friend invites, market or trading until $5 is spent"
        >
          Limited
        </Pill>
      )}
    </>
  );
}
