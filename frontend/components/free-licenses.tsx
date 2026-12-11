"use client";

import { useState } from "react";
import { Gift } from "lucide-react";

import { claimFreeLicenses, type Account } from "@/lib/api";
import { Button } from "@/components/ui/button";
import { Card, CardContent } from "@/components/ui/card";

/**
 * Claims the free-to-play licenses of the announced games. Nothing is scanned:
 * only these app ids are sent, and Steam grants the ones that are actually
 * free — the same thing the store's "Play game" button does.
 */
export function FreeLicenses({
  account,
  onError,
}: {
  account: Account;
  onError: (message: string) => void;
}): React.JSX.Element {
  const [busy, setBusy] = useState(false);
  const [result, setResult] = useState<string | null>(null);

  const running = account.status !== "Stopped" && account.status !== "Error";

  async function claim(): Promise<void> {
    setBusy(true);
    setResult(null);
    try {
      const response = await claimFreeLicenses(account.username);
      setResult(
        response.granted.length > 0
          ? `Added ${response.granted.length} game(s) to the account.`
          : response.message,
      );
    } catch (err) {
      onError(err instanceof Error ? err.message : "Request failed");
    } finally {
      setBusy(false);
    }
  }

  return (
    <Card className="rise-in">
      <CardContent className="flex flex-wrap items-center justify-between gap-3 p-4 sm:p-5">
        <div className="min-w-0">
          <p className="flex items-center gap-1.5 text-[11px] font-medium uppercase tracking-[0.2em] text-muted-foreground">
            <Gift className="size-3.5" /> Free licenses
          </p>
          <p className="mt-1 text-xs text-muted-foreground">
            {result ??
              "Adds the announced free-to-play games to this Steam account, so their playtime counts."}
          </p>
        </div>
        <Button
          size="sm"
          variant="secondary"
          disabled={busy || !running}
          title={running ? undefined : "Start the account first"}
          onClick={() => void claim()}
        >
          {busy ? "Asking Steam…" : "Claim free games"}
        </Button>
      </CardContent>
    </Card>
  );
}
