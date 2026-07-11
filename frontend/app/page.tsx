"use client";

import { useEffect, useState } from "react";
import { LogOut } from "lucide-react";

import { type Account } from "@/lib/api";
import { Button } from "@/components/ui/button";
import { AccountForm } from "@/components/account-form";
import { AccountsTable } from "@/components/accounts-table";

const RETRY_DELAY_MS = 5000;

export default function Home() {
  const [accounts, setAccounts] = useState<Account[] | null>(null);
  const [editing, setEditing] = useState<Account | null>(null);
  const [error, setError] = useState<string | null>(null);

  // Live status over server-sent events; the backend pushes on every change.
  useEffect(() => {
    let source: EventSource | null = null;
    let retryTimer: ReturnType<typeof setTimeout> | undefined;
    let closed = false;

    function connect() {
      source = new EventSource("/api/accounts/stream");
      source.onmessage = (event) => {
        setAccounts(JSON.parse(event.data) as Account[]);
        setError(null);
      };
      source.onerror = () => {
        source?.close();
        if (!closed) {
          setError("Connection lost — reconnecting…");
          retryTimer = setTimeout(connect, RETRY_DELAY_MS);
        }
      };
    }

    connect();
    return () => {
      closed = true;
      source?.close();
      if (retryTimer) {
        clearTimeout(retryTimer);
      }
    };
  }, []);

  const accountCount = accounts?.length ?? 0;
  const inGame =
    accounts?.filter((account) => account.status === "InGame").length ?? 0;

  return (
    <div className="min-h-dvh">
      <header className="sticky top-0 z-10 border-b border-border/70 bg-background/85 backdrop-blur">
        <div className="mx-auto flex h-14 max-w-4xl items-center justify-between px-6">
          <div className="flex items-center gap-3">
            <span className="glow-dot size-2 rounded-full bg-primary" aria-hidden />
            <span className="text-sm font-semibold uppercase tracking-[0.35em]">
              Presence
            </span>
          </div>
          <div className="flex items-center gap-4">
            <p className="text-[11px] uppercase tracking-[0.2em] text-muted-foreground">
              {accountCount} account{accountCount === 1 ? "" : "s"}
              <span className="mx-2 text-border">/</span>
              <span className={inGame > 0 ? "text-primary" : undefined}>
                {inGame} in-game
              </span>
            </p>
            <Button
              size="icon"
              variant="ghost"
              aria-label="Sign out"
              title="Sign out"
              onClick={() => {
                void fetch("/auth/logout", { method: "POST" }).then(() => {
                  window.location.href = "/login";
                });
              }}
            >
              <LogOut />
            </Button>
          </div>
        </div>
      </header>

      <main className="mx-auto max-w-4xl space-y-6 px-6 py-10">
        {error && (
          <p className="rounded-md border border-destructive/40 bg-destructive/10 px-4 py-2 text-sm text-destructive">
            {error}
          </p>
        )}

        <AccountsTable
          accounts={accounts}
          onEdit={(account) => {
            setEditing(account);
            document
              .getElementById("account-form")
              ?.scrollIntoView({ behavior: "smooth", block: "nearest" });
          }}
          onError={setError}
        />

        <div id="account-form">
          <AccountForm
            editing={editing}
            onSaved={() => setEditing(null)}
            onCancelEdit={() => setEditing(null)}
          />
        </div>
      </main>
    </div>
  );
}
