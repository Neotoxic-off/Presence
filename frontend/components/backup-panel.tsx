"use client";

import { useRef, useState } from "react";
import { Download, TriangleAlert, Upload } from "lucide-react";

import { restoreBackup } from "@/lib/api";
import { Button, buttonVariants } from "@/components/ui/button";
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from "@/components/ui/card";

/**
 * Zip export/import of everything that can't be rebuilt: accounts, goals,
 * stats, activity log and the refresh tokens. Artwork and the Steam catalog
 * are left out — they re-download on their own.
 */
export function BackupPanel({
  onError,
}: {
  onError: (message: string) => void;
}): React.JSX.Element {
  const [busy, setBusy] = useState(false);
  const [done, setDone] = useState<string | null>(null);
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
    setDone(null);
    try {
      const result = await restoreBackup(file);
      setDone(`${result.restored} file(s) restored — workers restarted.`);
    } catch (err) {
      onError(err instanceof Error ? err.message : "Request failed");
    } finally {
      setBusy(false);
    }
  }

  return (
    <Card className="rise-in">
      <CardHeader>
        <CardTitle className="text-[11px] font-semibold uppercase tracking-[0.25em] text-muted-foreground">
          Backup
        </CardTitle>
        <CardDescription>
          Accounts, goals, stats, activity log and refresh tokens. Artwork and the app catalog are
          not included — they re-download on their own.
        </CardDescription>
      </CardHeader>
      <CardContent className="space-y-3">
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
            disabled={busy}
            onClick={() => fileInput.current?.click()}
          >
            <Upload /> {busy ? "Restoring…" : "Restore…"}
          </Button>
          {done && <span className="text-xs text-success">{done}</span>}
        </div>

        <p className="flex items-start gap-2 text-xs text-warning">
          <TriangleAlert className="mt-0.5 size-3.5 shrink-0" />
          The archive holds credentials. If PRESENCE_SECRETS_KEY is set they stay encrypted — and
          the same key is needed to restore them elsewhere.
        </p>
      </CardContent>
    </Card>
  );
}
