"use client";

import { useEffect, useRef, useState } from "react";
import { Download, TriangleAlert, Upload } from "lucide-react";

import { getScheduledBackups, restoreBackup, type ScheduledBackups } from "@/lib/api";
import { toast } from "@/lib/toast";
import { Button, buttonVariants } from "@/components/ui/button";
import { InfoTip } from "@/components/ui/info-tip";
import { RelativeTime } from "@/components/ui/relative-time";
import { SettingsSection } from "@/components/settings-section";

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
  const [scheduled, setScheduled] = useState<ScheduledBackups | null>(null);
  const fileInput = useRef<HTMLInputElement>(null);

  useEffect(() => {
    let cancelled = false;
    getScheduledBackups().then(
      (result) => {
        if (!cancelled) setScheduled(result);
      },
      (err: unknown) => {
        if (!cancelled) onError(err instanceof Error ? err.message : "Request failed");
      },
    );
    return (): void => {
      cancelled = true;
    };
  }, [onError]);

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
    <SettingsSection
      title="Backup"
      description={
        <>
          Everything but artwork, in one archive.
          <InfoTip label="What a backup holds">
            Accounts, goals, stats, activity log, integrations, notifications and refresh tokens.
            Artwork and the app catalog are not included: they re-download on their own.
          </InfoTip>
        </>
      }
    >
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

      {scheduled && <DailyBackupLine scheduled={scheduled} />}

      <p className="flex items-start gap-2 text-xs text-warning">
        <TriangleAlert className="mt-0.5 size-3.5 shrink-0" />
        The archive holds the accounts&apos; Steam refresh tokens and the integration secrets,
        encrypted with the secrets key, which no backup contains. Keep a copy of
        PRESENCE_SECRETS_KEY, or of /data/secrets.key, away from this server: a restore needs it.
      </p>
    </SettingsSection>
  );
}

/** When the newest daily backup ran, and how many the server keeps. */
function DailyBackupLine({ scheduled }: { scheduled: ScheduledBackups }): React.JSX.Element {
  const [newest] = scheduled.backups;
  const place = <code className="text-foreground">{scheduled.directory}</code>;

  return (
    <p className="text-[13px] text-muted-foreground">
      {newest ? (
        <>
          Daily backup: last <RelativeTime iso={newest.createdAt} now={new Date()} />,{" "}
          {scheduled.backups.length} of {scheduled.kept} kept in {place}.
        </>
      ) : (
        <>No daily backup yet: the first one runs shortly after Presence starts, in {place}.</>
      )}
    </p>
  );
}
