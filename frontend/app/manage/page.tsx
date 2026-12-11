"use client";

import { useState } from "react";

import { type Account } from "@/lib/api";
import { useAccountsStream } from "@/lib/use-accounts-stream";
import { PAGE_CONTAINER, SiteHeader } from "@/components/site-header";
import { AccountForm } from "@/components/account-form";
import { AccountsTable } from "@/components/accounts-table";
import { BackupPanel } from "@/components/backup-panel";
import { BulkImport } from "@/components/bulk-import";
import { ErrorBanner } from "@/components/error-banner";
import { GameCatalog } from "@/components/game-catalog";

interface CatalogTarget {
  username: string;
  appId: number;
  gameName: string | null;
  extraAppIds: number[];
}

function targetOf(account: Account): CatalogTarget {
  return {
    username: account.username,
    appId: account.appId,
    gameName: account.gameName,
    extraAppIds: account.extraAppIds,
  };
}

/** Full-screen game picker, opened from the table or right after a creation. */
function CatalogOverlay({
  target,
  onDone,
}: {
  target: CatalogTarget | null;
  onDone: () => void;
}): React.JSX.Element | null {
  if (!target) {
    return null;
  }

  return (
    <GameCatalog
      username={target.username}
      appId={target.appId}
      gameName={target.gameName}
      extraAppIds={target.extraAppIds}
      onClose={onDone}
      onSaved={onDone}
    />
  );
}

export default function ManagePage(): React.JSX.Element {
  const { accounts, error, setError } = useAccountsStream();
  const [editing, setEditing] = useState<Account | null>(null);
  const [catalogTarget, setCatalogTarget] = useState<CatalogTarget | null>(null);

  return (
    <div className="min-h-dvh">
      <SiteHeader crumb={accounts === null ? undefined : `${accounts.length} accounts`} />

      <main className={`${PAGE_CONTAINER} flex flex-col gap-5 pt-7 pb-14`}>
        <h1 className="text-[28px] leading-[1.15] font-semibold tracking-[-0.02em]">Manage</h1>

        <ErrorBanner message={error} />

        <AccountForm
          key={editing?.username ?? "new"}
          editing={editing}
          onSaved={() => {
            setEditing(null);
          }}
          onCancelEdit={() => {
            setEditing(null);
          }}
          onCreated={(username) => {
            setCatalogTarget({ username, appId: 0, gameName: null, extraAppIds: [] });
          }}
        />

        <AccountsTable
          accounts={accounts}
          onEdit={setEditing}
          onError={setError}
          onConfigureGames={(account) => {
            setCatalogTarget(targetOf(account));
          }}
        />

        <BulkImport onError={setError} />
        <BackupPanel onError={setError} />
      </main>

      <CatalogOverlay
        target={catalogTarget}
        onDone={() => {
          setCatalogTarget(null);
        }}
      />
    </div>
  );
}
