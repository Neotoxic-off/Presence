"use client";

import { useState } from "react";

import { PAGE_CONTAINER, SiteHeader } from "@/components/site-header";
import { BackupPanel } from "@/components/backup-panel";
import { ErrorBanner } from "@/components/error-banner";
import { IntegrationsPanel } from "@/components/integrations-panel";
import { UsersPanel } from "@/components/users-panel";

export default function SettingsPage(): React.JSX.Element {
  const [error, setError] = useState<string | null>(null);

  return (
    <div className="min-h-dvh">
      <SiteHeader />

      <main className={`${PAGE_CONTAINER} flex flex-col gap-6 pt-6 pb-16`}>
        <h1 className="text-[40px] leading-[1.05] font-extrabold tracking-[-0.02em] sm:text-[56px]">
          Settings
        </h1>

        <ErrorBanner message={error} />

        <UsersPanel />
        <IntegrationsPanel />
        <BackupPanel onError={setError} />
      </main>
    </div>
  );
}
