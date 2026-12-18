"use client";

import { useEffect, useState } from "react";

import {
  deviceLabel,
  listSessions,
  revokeOtherSessions,
  revokeSession,
  type SignInSession,
} from "@/lib/sessions";
import { toast } from "@/lib/toast";
import { cn } from "@/lib/utils";
import { Button } from "@/components/ui/button";
import { RelativeTime } from "@/components/ui/relative-time";
import { RemoveButton } from "@/components/ui/remove-button";
import { LIST_SURFACE, SettingsSection } from "@/components/settings-section";

function messageOf(err: unknown): string {
  return err instanceof Error ? err.message : "Request failed";
}

function SessionRow({
  session,
  onRevoked,
}: {
  session: SignInSession;
  onRevoked: (id: string) => void;
}): React.JSX.Element {
  const [busy, setBusy] = useState(false);
  const label = deviceLabel(session.device);
  const now = new Date();

  async function revoke(): Promise<void> {
    setBusy(true);
    try {
      await revokeSession(session.id);
      onRevoked(session.id);
      toast(`Signed out ${label}.`);
    } catch (err) {
      toast(`${label}: ${messageOf(err)}`);
    } finally {
      setBusy(false);
    }
  }

  return (
    <li className="flex flex-wrap items-center gap-x-3 gap-y-2 px-3.5 py-3">
      <div className="min-w-0 flex-1">
        <p className="truncate font-semibold" title={session.device ?? undefined}>
          {label}
          {session.current && (
            <span className="font-normal text-muted-foreground"> · this browser</span>
          )}
        </p>
        <p className="text-xs text-muted-foreground">
          Signed in <RelativeTime iso={session.createdAt} now={now} /> · last seen{" "}
          <RelativeTime iso={session.lastSeenAt} now={now} />
        </p>
      </div>
      {!session.current && (
        <RemoveButton
          label={`Sign out ${label}`}
          question={`Sign out ${label}?`}
          consequence="That browser has to sign in again."
          action="Sign out"
          pending={busy}
          onConfirm={() => {
            void revoke();
          }}
        />
      )}
    </li>
  );
}

/** Settings → Signed in: the browsers of this user, each one signed out on its own or all at once. */
export function SessionsPanel(): React.JSX.Element {
  const [sessions, setSessions] = useState<SignInSession[] | null>(null);
  const [loadError, setLoadError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  useEffect(() => {
    let cancelled = false;
    listSessions().then(
      (list) => {
        if (!cancelled) setSessions(list);
      },
      (err: unknown) => {
        if (!cancelled) setLoadError(messageOf(err));
      },
    );
    return (): void => {
      cancelled = true;
    };
  }, []);

  async function signOutOthers(): Promise<void> {
    setBusy(true);
    try {
      await revokeOtherSessions();
      setSessions((current) => current?.filter((session) => session.current) ?? null);
      toast("Signed out every other browser.");
    } catch (err) {
      toast(messageOf(err));
    } finally {
      setBusy(false);
    }
  }

  const others = sessions?.filter((session) => !session.current).length ?? 0;

  return (
    <SettingsSection title="Signed in" description="The browsers signed in as you.">
      {loadError && <p className="text-[13px] text-destructive">{loadError}</p>}
      {sessions && sessions.length > 0 && (
        <ul className={cn(LIST_SURFACE, "divide-y divide-divider")}>
          {sessions.map((session) => (
            <SessionRow
              key={session.id}
              session={session}
              onRevoked={(id) => {
                setSessions((current) => current?.filter((other) => other.id !== id) ?? null);
              }}
            />
          ))}
        </ul>
      )}
      {others > 0 && (
        <Button
          size="sm"
          variant="outline"
          className="self-start"
          pending={busy}
          onClick={() => void signOutOthers()}
        >
          Sign out every other browser
        </Button>
      )}
    </SettingsSection>
  );
}
