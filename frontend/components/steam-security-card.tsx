"use client";

import { useEffect, useRef, useState } from "react";
import { MonitorSmartphone, ShieldCheck, ShieldX, Trash2 } from "lucide-react";

import { formatRelativeTime } from "@/lib/format";
import {
  getSecurity,
  insightFailureOf,
  revokeSession,
  type SignInSession,
  type SteamGuardState,
} from "@/lib/steam-insights";
import { toast } from "@/lib/toast";
import { InsightCard, useInsight } from "@/components/steam-insight-card";
import { TileBadge } from "@/components/game-tile";
import { Button } from "@/components/ui/button";
import { Dialog } from "@/components/ui/dialog";
import { EmptyState } from "@/components/ui/empty-state";
import { Pill } from "@/components/ui/pill";
import { useCan } from "@/components/session-gate";

const HEADING_ID = "steam-security-heading";

const STEAM_GUARD: Record<SteamGuardState, { label: string; hint: string }> = {
  mobile: { label: "Mobile authenticator", hint: "Sign-in codes come from the Steam mobile app." },
  email: {
    label: "Email codes",
    hint: "Sign-in codes are sent by email. The mobile authenticator is safer.",
  },
  none: {
    label: "Off",
    hint: "The password alone signs in. Turn Steam Guard on in the Steam mobile app.",
  },
  unknown: { label: "Unknown", hint: "Steam did not say which protection is on." },
};

function sessionDetails(session: SignInSession): string {
  const seen = session.lastSeen && `seen ${formatRelativeTime(session.lastSeen, new Date())}`;
  return [session.platform, session.location, seen].filter(Boolean).join(" · ");
}

function SessionRow({
  session,
  onRevoke,
}: {
  session: SignInSession;
  onRevoke: ((session: SignInSession) => void) | null;
}): React.JSX.Element {
  return (
    <li className="flex items-center gap-3 border-b border-divider py-2 last:border-b-0">
      <MonitorSmartphone className="size-4 shrink-0 text-muted-foreground" aria-hidden />
      <div className="min-w-0 flex-1">
        <p className="truncate text-sm font-medium">{session.deviceName}</p>
        <p className="truncate text-[13px] text-muted-foreground">{sessionDetails(session)}</p>
      </div>
      {session.isPresence ? (
        <TileBadge tone="neutral" title="The session Presence runs on">
          This app
        </TileBadge>
      ) : (
        onRevoke && (
          <Button
            size="icon"
            variant="remove"
            aria-label={`Revoke ${session.deviceName}`}
            title="Revoke"
            onClick={() => {
              onRevoke(session);
            }}
          >
            <Trash2 aria-hidden />
          </Button>
        )
      )}
    </li>
  );
}

function RevokeDialog({
  session,
  revokingId,
  onConfirm,
  onClose,
}: {
  session: SignInSession;
  /** The session whose revoke is in flight, if any; one at a time. */
  revokingId: string | null;
  onConfirm: () => void;
  onClose: () => void;
}): React.JSX.Element {
  const busy = revokingId !== null;
  const otherInFlight = busy && revokingId !== session.id;
  return (
    <Dialog
      title={`Revoke ${session.deviceName}?`}
      description={sessionDetails(session)}
      onClose={onClose}
    >
      <div className="flex flex-col gap-4 px-5 py-4">
        <p className="text-[13px] text-muted-foreground">
          This device is signed out of Steam. It needs the password and Steam Guard to sign in
          again.
        </p>
        <p role="status" className="text-[13px] font-medium empty:hidden">
          {otherInFlight &&
            "Another device is still being revoked. Revoke this one once it is done."}
        </p>
        <div className="flex justify-end gap-2">
          <Button variant="outline" onClick={onClose}>
            Cancel
          </Button>
          <Button
            variant="destructive"
            pending={busy && !otherInFlight}
            aria-disabled={otherInFlight}
            className="aria-disabled:opacity-50"
            onClick={onConfirm}
          >
            Revoke
          </Button>
        </div>
      </div>
    </Dialog>
  );
}

/** Steam Guard state and the devices signed in to the account, each one revocable but this app. */
export function SecurityCard({ username }: { username: string }): React.JSX.Element {
  const load = useInsight(username, getSecurity);
  const [confirming, setConfirming] = useState<SignInSession | null>(null);
  const [revokingId, setRevokingId] = useState<string | null>(null);
  const [revoked, setRevoked] = useState<readonly string[]>([]);
  const [notice, setNotice] = useState<string | null>(null);
  const focusHeading = useRef(false);
  const canRevoke = useCan("revokeDevices");

  // The revoked row took the dialog's opener with it: park the focus on the card instead.
  useEffect(() => {
    if (focusHeading.current) {
      focusHeading.current = false;
      document.getElementById(HEADING_ID)?.focus();
    }
  });

  async function revoke(session: SignInSession): Promise<void> {
    // The open dialog already says another revoke is running.
    if (revokingId !== null) {
      return;
    }
    setRevokingId(session.id);
    try {
      await revokeSession(username, session.id);
      setRevoked((ids) => [...ids, session.id]);
      setNotice(null);
      toast(`${session.deviceName} was signed out of Steam.`);
      focusHeading.current = true;
    } catch (error) {
      const failure = insightFailureOf(error);
      setNotice(
        failure.kind === "not-running" ? "Start the account to revoke a device." : failure.message,
      );
      // The list may be stale (a device already gone): read it again.
      load.reload();
    } finally {
      setRevokingId(null);
      // The dialog may have been closed and another device's opened meanwhile: leave that one.
      setConfirming((open) => (open?.id === session.id ? null : open));
    }
  }

  return (
    <InsightCard id={HEADING_ID} title="Security" load={load}>
      {(security) => {
        const sessions = security.sessions.filter((session) => !revoked.includes(session.id));
        const guard = STEAM_GUARD[security.steamGuard];
        return (
          <>
            <div>
              <Pill
                tone={security.steamGuard === "none" ? "warning" : "neutral"}
                icon={security.steamGuard === "none" ? <ShieldX /> : <ShieldCheck />}
              >
                Steam Guard: {guard.label}
              </Pill>
              <p className="mt-1 text-[13px] text-muted-foreground">{guard.hint}</p>
            </div>
            <h3 className="card-subhead">Signed-in devices</h3>
            {sessions.length === 0 ? (
              <EmptyState>Steam lists no signed-in device.</EmptyState>
            ) : (
              <ul aria-label="Signed-in devices">
                {sessions.map((session) => (
                  <SessionRow
                    key={session.id}
                    session={session}
                    onRevoke={canRevoke ? setConfirming : null}
                  />
                ))}
              </ul>
            )}
            <p role="status" className="text-[13px] empty:hidden">
              {notice}
            </p>
            {confirming && (
              <RevokeDialog
                session={confirming}
                revokingId={revokingId}
                onConfirm={() => void revoke(confirming)}
                onClose={() => {
                  setConfirming(null);
                }}
              />
            )}
          </>
        );
      }}
    </InsightCard>
  );
}
