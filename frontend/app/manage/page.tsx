"use client";

import { useState } from "react";

import { type Account } from "@/lib/api";
import { useAccountsStream } from "@/lib/use-accounts-stream";
import { SiteHeader } from "@/components/site-header";
import { AccountForm } from "@/components/account-form";
import { AccountsTable } from "@/components/accounts-table";
import { GameCatalog } from "@/components/game-catalog";

interface CatalogTarget {
  username: string;
  appId: number;
  gameName: string | null;
  extraAppIds: number[];
}

export default function ManagePage() {
  const { accounts, error, setError } = useAccountsStream();
  const [editing, setEditing] = useState<Account | null>(null);
  const [catalogTarget, setCatalogTarget] = useState<CatalogTarget | null>(null);

  return (
    <div className="min-h-dvh">
      <SiteHeader />

      <main className="mx-auto max-w-4xl space-y-6 px-6 py-10">
        {error && (
          <p className="rounded-md border border-destructive/40 bg-destructive/10 px-4 py-2 text-sm text-destructive">
            {error}
          </p>
        )}

        <AccountForm
          editing={editing}
          onSaved={() => setEditing(null)}
          onCancelEdit={() => setEditing(null)}
          onCreated={(username) =>
            // Step 2: the account exists, now pick its games.
            setCatalogTarget({ username, appId: 0, gameName: null, extraAppIds: [] })
          }
        />

        <AccountsTable
          accounts={accounts}
          onEdit={setEditing}
          onError={setError}
          onConfigureGames={(account) =>
            setCatalogTarget({
              username: account.username,
              appId: account.appId,
              gameName: account.gameName,
              extraAppIds: account.extraAppIds,
            })
          }
        />
      </main>

      {catalogTarget && (
        <GameCatalog
          username={catalogTarget.username}
          appId={catalogTarget.appId}
          gameName={catalogTarget.gameName}
          extraAppIds={catalogTarget.extraAppIds}
          onClose={() => setCatalogTarget(null)}
          onSaved={() => setCatalogTarget(null)}
        />
      )}
    </div>
  );
}
