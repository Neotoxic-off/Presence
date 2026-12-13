"use client";

import { useState } from "react";
import { Globe, PackagePlus, PackageX, Store } from "lucide-react";

import { formatRelativeTime } from "@/lib/format";
import {
  claimFreeDlc,
  countryLabel,
  freeDlcLine,
  getStoreOverview,
  licenseName,
  removeClaimedLicenses,
  toggled,
  type ClaimedLicense,
} from "@/lib/store-licenses";
import { toast } from "@/lib/toast";
import { cn } from "@/lib/utils";
import { GameCapsule } from "@/components/game-capsule";
import { InsightCard, useInsight } from "@/components/steam-insight-card";
import { useCan } from "@/components/session-gate";
import { Button } from "@/components/ui/button";
import { Dialog } from "@/components/ui/dialog";
import { Pill } from "@/components/ui/pill";

function LicenseRow({
  license,
  checked,
  onToggle,
}: {
  license: ClaimedLicense;
  checked: boolean;
  /** Null for a role that cannot remove licences: the row is listed without its box. */
  onToggle: (() => void) | null;
}): React.JSX.Element {
  const name = licenseName(license);
  return (
    <li className="border-b border-divider last:border-b-0">
      <label className={cn("flex items-center gap-3 py-2", onToggle && "cursor-pointer")}>
        {onToggle && (
          <input
            type="checkbox"
            checked={checked}
            onChange={onToggle}
            aria-label={`Select ${name}`}
            className="size-4 shrink-0 accent-[var(--foreground)]"
          />
        )}
        <GameCapsule
          appId={license.appId}
          className="h-7 w-[74px] shrink-0 rounded-sm"
          fallbackLabel=""
        />
        <span className="min-w-0 flex-1">
          <span className="block truncate text-sm font-medium">{name}</span>
          <span className="block truncate text-[13px] text-muted-foreground">
            Added {formatRelativeTime(license.claimedAt, new Date())}
          </span>
        </span>
      </label>
    </li>
  );
}

function RemoveDialog({
  licenses,
  removing,
  onConfirm,
  onClose,
}: {
  licenses: readonly ClaimedLicense[];
  removing: boolean;
  onConfirm: () => void;
  onClose: () => void;
}): React.JSX.Element {
  const count = licenses.length;
  return (
    <Dialog
      title={`Remove ${String(count)} licence${count === 1 ? "" : "s"}?`}
      description={licenses.map(licenseName).join(", ")}
      onClose={onClose}
    >
      <div className="flex flex-col gap-4 px-5 py-4">
        <p className="text-[13px] text-muted-foreground">
          Steam takes {count === 1 ? "it" : "them"} off the account. A licence can only be added
          back while it is still free: once a giveaway ends, it is gone for good.
        </p>
        <div className="flex justify-end gap-2">
          <Button variant="outline" onClick={onClose}>
            Cancel
          </Button>
          <Button variant="destructive" pending={removing} onClick={onConfirm}>
            Remove
          </Button>
        </div>
      </div>
    </Dialog>
  );
}

/**
 * The account's store side: its region, the free DLC of the games it owns,
 * and the licences Presence added, which can be removed again. Only those are
 * listed: a licence Presence did not add is never offered for removal.
 */
export function StoreLicensesCard({ username }: { username: string }): React.JSX.Element {
  const load = useInsight(username, getStoreOverview);
  const canChange = useCan("changeLibrary");
  const [selected, setSelected] = useState<readonly number[]>([]);
  const [confirming, setConfirming] = useState(false);
  const [busy, setBusy] = useState<"dlc" | "remove" | null>(null);
  const [notice, setNotice] = useState<string | null>(null);

  async function claimDlc(): Promise<void> {
    setBusy("dlc");
    setNotice(null);
    try {
      toast((await claimFreeDlc(username)).message);
      load.reload();
    } catch (error) {
      setNotice(error instanceof Error ? error.message : "Request failed");
    } finally {
      setBusy(null);
    }
  }

  async function remove(appIds: readonly number[]): Promise<void> {
    setBusy("remove");
    setNotice(null);
    try {
      const result = await removeClaimedLicenses(username, appIds);
      toast(result.message);
      setSelected([]);
      load.reload();
    } catch (error) {
      setNotice(error instanceof Error ? error.message : "Request failed");
    } finally {
      setBusy(null);
      setConfirming(false);
    }
  }

  return (
    <InsightCard id="store-licenses-heading" title="Store & licences" icon={<Store />} load={load}>
      {(overview) => {
        const region = countryLabel(overview.country);
        // The list may have shrunk since the boxes were ticked: only what is still listed counts.
        const chosen = overview.claimed.filter((license) => selected.includes(license.appId));
        return (
          <>
            <div>
              <Pill icon={<Globe />} tone={region ? "neutral" : "muted"}>
                Store region: {region ?? "read when the account next logs on"}
              </Pill>
              <p className="mt-1 text-[13px] text-muted-foreground">
                A claim this region cannot take says so in its reason.
              </p>
            </div>

            <h3 className="shelf-title">Free DLC for owned games</h3>
            <div className="flex flex-wrap items-center justify-between gap-3">
              <p className="text-[13px] text-muted-foreground">
                {freeDlcLine(overview.freeDlc, new Date())}
              </p>
              {canChange && (
                <Button
                  size="sm"
                  variant="secondary"
                  pending={busy === "dlc"}
                  disabled={busy !== null}
                  onClick={() => void claimDlc()}
                >
                  {busy !== "dlc" && <PackagePlus />} Claim free DLC
                </Button>
              )}
            </div>

            <h3 className="shelf-title">Added by Presence</h3>
            {overview.claimed.length === 0 ? (
              <p className="text-[13px] text-muted-foreground">
                Nothing yet. Licences Presence claims show up here, and only those can be removed.
              </p>
            ) : (
              <>
                <ul aria-label="Licences added by Presence" className="max-h-80 overflow-y-auto">
                  {overview.claimed.map((license) => (
                    <LicenseRow
                      key={license.appId}
                      license={license}
                      checked={selected.includes(license.appId)}
                      onToggle={
                        canChange
                          ? (): void => {
                              setSelected((current) => toggled(current, license.appId));
                            }
                          : null
                      }
                    />
                  ))}
                </ul>
                <div className={cn("flex flex-wrap items-center gap-3", !canChange && "hidden")}>
                  <Button
                    size="sm"
                    variant="destructive"
                    disabled={chosen.length === 0 || !overview.live || busy !== null}
                    onClick={() => {
                      setConfirming(true);
                    }}
                  >
                    <PackageX /> Remove selected
                    {chosen.length > 0 && ` (${String(chosen.length)})`}
                  </Button>
                  {!overview.live && (
                    <p className="text-[13px] text-muted-foreground">
                      Start the account to remove licences.
                    </p>
                  )}
                </div>
              </>
            )}
            <p role="status" className="text-[13px] empty:hidden">
              {notice}
            </p>
            {confirming && (
              <RemoveDialog
                licenses={chosen}
                removing={busy === "remove"}
                onConfirm={() => void remove(chosen.map((license) => license.appId))}
                onClose={() => {
                  setConfirming(false);
                }}
              />
            )}
          </>
        );
      }}
    </InsightCard>
  );
}
