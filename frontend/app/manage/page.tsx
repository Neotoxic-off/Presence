"use client";

import { useState } from "react";
import { Plus } from "lucide-react";

import { type Account } from "@/lib/api";
import { useAccountsStream } from "@/lib/use-accounts-stream";
import { PAGE_CONTAINER, SiteHeader } from "@/components/site-header";
import { AccountList } from "@/components/account-list";
import { AccountSettings } from "@/components/account-settings";
import { ErrorBanner } from "@/components/error-banner";
import { GameCatalog } from "@/components/game-catalog";
import { LinkDialog } from "@/components/link-dialog";
import { Button } from "@/components/ui/button";
import { useCan } from "@/components/session-gate";

interface CatalogTarget {
  username: string;
  appId: number;
  gameName: string | null;
  extraAppIds: number[];
}

/** Who the QR dialog signs in: null for a new account. */
interface LinkTarget {
  username: string | null;
}

function targetOf(account: Account): CatalogTarget {
  return {
    username: account.username,
    appId: account.appId,
    gameName: account.gameName,
    extraAppIds: account.extraAppIds,
  };
}

/** Full-screen game picker, opened from the list or right after a new account is linked. */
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
  const [linkTarget, setLinkTarget] = useState<LinkTarget | null>(null);
  const canLink = useCan("linkAccounts");
  // Frozen copy, so live pushes don't reset the fields being edited.
  const [settingsTarget, setSettingsTarget] = useState<Account | null>(null);
  const [catalogTarget, setCatalogTarget] = useState<CatalogTarget | null>(null);

  function handleLinked(username: string | null): void {
    const isNew = linkTarget?.username === null;
    setLinkTarget(null);
    // A new account picks its games next; a re-linked one keeps its own.
    if (isNew && username) {
      setCatalogTarget({ username, appId: 0, gameName: null, extraAppIds: [] });
    }
  }

  return (
    <div className="min-h-dvh">
      <SiteHeader accountCount={accounts?.length ?? null} />

      <main className={`${PAGE_CONTAINER} flex flex-col gap-6 pt-6 pb-16`}>
        <div className="flex flex-wrap items-end justify-between gap-3">
          <h1 className="text-[40px] leading-[1.05] font-extrabold tracking-[-0.02em] sm:text-[56px]">
            Accounts
          </h1>
          {canLink && (
            <Button
              variant="primary"
              onClick={() => {
                setLinkTarget({ username: null });
              }}
            >
              <Plus /> Add account
            </Button>
          )}
        </div>

        <ErrorBanner message={error} />

        <AccountList
          accounts={accounts}
          onError={setError}
          onPickGames={(account) => {
            setCatalogTarget(targetOf(account));
          }}
          onSettings={setSettingsTarget}
          onRelink={(account) => {
            setLinkTarget({ username: account.username });
          }}
        />
      </main>

      {linkTarget && (
        <LinkDialog
          username={linkTarget.username}
          onClose={() => {
            setLinkTarget(null);
          }}
          onLinked={handleLinked}
        />
      )}

      {settingsTarget && (
        <AccountSettings
          key={settingsTarget.username}
          account={settingsTarget}
          onClose={() => {
            setSettingsTarget(null);
          }}
        />
      )}

      <CatalogOverlay
        target={catalogTarget}
        onDone={() => {
          setCatalogTarget(null);
        }}
      />
    </div>
  );
}
