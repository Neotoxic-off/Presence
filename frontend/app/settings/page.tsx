"use client";

import { useState } from "react";

import { PAGE_CONTAINER, SiteHeader } from "@/components/site-header";
import { ApiTokensPanel } from "@/components/api-tokens-panel";
import { AuditPanel } from "@/components/audit-panel";
import { BackupPanel } from "@/components/backup-panel";
import { ErrorBanner } from "@/components/error-banner";
import { IntegrationsPanel } from "@/components/integrations-panel";
import { SessionsPanel } from "@/components/sessions-panel";
import { useCan, useMe } from "@/components/session-gate";
import { UsersPanel } from "@/components/users-panel";

const CHANGELOG_URL = "https://github.com/Neotoxic-off/Presence/blob/master/CHANGELOG.md";

export default function SettingsPage(): React.JSX.Element {
  const [error, setError] = useState<string | null>(null);
  // Operators open Settings for their API tokens only.
  const isAdmin = useCan("manageSettings");
  const version = useMe()?.version;

  return (
    <div className="min-h-dvh">
      <SiteHeader />

      <main className={`${PAGE_CONTAINER} flex flex-col gap-12 pt-6 pb-16`}>
        <h1 className="text-[40px] leading-[1.05] font-extrabold tracking-[-0.02em] sm:text-[56px]">
          Settings
        </h1>

        <ErrorBanner message={error} />

        {isAdmin && <UsersPanel />}
        {isAdmin && <AuditPanel />}
        <SessionsPanel />
        <ApiTokensPanel />
        {isAdmin && <IntegrationsPanel />}
        {isAdmin && <BackupPanel onError={setError} />}

        {version && (
          <a
            href={CHANGELOG_URL}
            target="_blank"
            rel="noreferrer"
            className="self-start text-xs text-muted-foreground hover:text-foreground"
          >
            Presence {version}
          </a>
        )}
      </main>
    </div>
  );
}
