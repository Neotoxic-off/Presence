"use client";

import { useRef, useState } from "react";
import { Download, TriangleAlert, Upload } from "lucide-react";

import { restoreBackup } from "@/lib/api";
import { toast } from "@/lib/toast";
import { Button, buttonVariants } from "@/components/ui/button";
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from "@/components/ui/card";
import { InfoTip } from "@/components/ui/info-tip";

/**
 * Zip export/import of everything that can't be rebuilt: accounts, goals,
 * stats, activity log, integrations, notifications and the refresh tokens.
 * Artwork and the Steam catalog are left out — they re-download on their own.
 */
export function BackupPanel({
  onError,
}: {
  onError: (message: string) => void;
}): React.JSX.Element {
  const [busy, setBusy] = useState(false);
  const fileInput = useRef<HTMLInputElement>(null);

  async function restore(file: File): Promise<void> {
    if (
      !window.confirm(
        `Restore from '${file.name}'? Every account, token and stat is replaced ` +
          "by the archive's, and the workers restart.",
      )
    ) {
      return;
    }

    setBusy(true);
    try {
      const result = await restoreBackup(file);
      toast(`${result.restored} file(s) restored — workers restarted.`);
    } catch (err) {
      onError(err instanceof Error ? err.message : "Request failed");
    } finally {
      setBusy(false);
    }
  }

  return (
    <Card>
      <CardHeader className="border-b border-divider px-3.5 py-3">
        <CardTitle>Backup</CardTitle>
        <CardDescription className="flex items-center gap-2">
          Everything but artwork, in one archive.
          <InfoTip label="What a backup holds">
            Accounts, goals, stats, activity log, integrations, notifications and refresh tokens.
            Artwork and the app catalog are not included: they re-download on their own.
          </InfoTip>
        </CardDescription>
      </CardHeader>
      <CardContent className="space-y-3 p-3.5">
        <div className="flex flex-wrap items-center gap-2">
          <a
            href="/api/backup"
            download
            className={buttonVariants({ size: "sm", variant: "outline" })}
          >
            <Download /> Download backup
          </a>
          <input
            ref={fileInput}
            type="file"
            accept=".zip,application/zip"
            className="hidden"
            onChange={(event) => {
              const file = event.target.files?.[0];
              event.target.value = "";
              if (file) void restore(file);
            }}
          />
          <Button
            size="sm"
            variant="outline"
            pending={busy}
            onClick={() => fileInput.current?.click()}
          >
            {!busy && <Upload />} Restore…
          </Button>
        </div>

        <p className="flex items-start gap-2 text-xs text-warning">
          <TriangleAlert className="mt-0.5 size-3.5 shrink-0" />
          The archive holds the accounts&apos; Steam refresh tokens and the integration secrets,
          encrypted with the secrets key. Restoring on another server needs the same key.
        </p>
      </CardContent>
    </Card>
  );
}
