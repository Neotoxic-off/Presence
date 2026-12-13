"use client";

import { useState } from "react";
import {
  CircleCheck,
  CircleHelp,
  ExternalLink,
  History,
  ListChecks,
  QrCode,
  TriangleAlert,
  UserPen,
} from "lucide-react";

import { isOnlineStatus, updateAccount, type Account, type OnlineStatus } from "@/lib/api";
import {
  checklistSummary,
  credentialChangeLabel,
  getChecklist,
  getLinkHistory,
  getProfile,
  isoOf,
  linkEventLabel,
  personaNameError,
  PRIVACY_PARTS,
  privacyText,
  relinkReason,
  renamePersona,
  STEAM_AVATAR_URL,
  STEAM_PRIVACY_URL,
  tokenExpiryText,
  type ChecklistItem,
  type Profile,
} from "@/lib/account-tools";
import { formatRelativeTime } from "@/lib/format";
import { insightFailureOf } from "@/lib/steam-insights";
import { toast } from "@/lib/toast";
import { cn } from "@/lib/utils";
import { ONLINE_STATUS_OPTIONS } from "@/components/account-settings";
import { useCan } from "@/components/session-gate";
import { InsightCard, useInsight } from "@/components/steam-insight-card";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";

const SELECT_CLASS =
  "flex h-8 w-full rounded-md border border-input bg-background px-3 text-sm text-foreground transition-colors hover:border-meter";

function ExternalSteamLink({
  href,
  children,
}: {
  href: string;
  children: React.ReactNode;
}): React.JSX.Element {
  return (
    <a
      href={href}
      target="_blank"
      rel="noreferrer"
      className="inline-flex items-center gap-1 text-[13px] font-medium underline-offset-4 hover:underline [&_svg]:size-3"
    >
      {children}
      <ExternalLink aria-hidden />
      <span className="sr-only">(opens Steam in a new tab)</span>
    </a>
  );
}

/** Severity reads from the icon and the weight, as everywhere else: no hue of its own. */
function StatusIcon({ item }: { item: ChecklistItem }): React.JSX.Element {
  const className = "mt-0.5 size-4 shrink-0";
  if (item.status === "ok") {
    return <CircleCheck aria-label="OK" className={cn(className, "text-muted-foreground")} />;
  }
  if (item.status === "fix") {
    return <TriangleAlert aria-label="To fix" className={className} />;
  }
  return <CircleHelp aria-label="Unknown" className={cn(className, "text-muted-foreground")} />;
}

function CheckRow({ item }: { item: ChecklistItem }): React.JSX.Element {
  return (
    <li className="flex items-start gap-3 border-b border-divider py-2.5 last:border-b-0">
      <StatusIcon item={item} />
      <div className="flex min-w-0 flex-1 flex-col gap-1">
        <p className="flex flex-wrap items-baseline justify-between gap-x-3 text-sm">
          <span className={cn(item.status === "fix" && "font-semibold")}>{item.label}</span>
          <span className="text-[13px] text-muted-foreground">{item.detail}</span>
        </p>
        {item.status === "fix" && (
          <p className="flex flex-wrap items-baseline gap-x-2 text-[13px] text-muted-foreground">
            <span>{item.fix}</span>
            <ExternalSteamLink href={item.helpUrl}>How to fix</ExternalSteamLink>
          </p>
        )}
      </div>
    </li>
  );
}

function ChecklistCard({ username }: { username: string }): React.JSX.Element {
  const load = useInsight(username, getChecklist);
  const now = new Date();

  return (
    <InsightCard id="account-checklist-heading" title="Checklist" icon={<ListChecks />} load={load}>
      {(checklist) => (
        <>
          <p className="flex items-baseline justify-between gap-3 text-[13px] text-muted-foreground">
            <span>{checklistSummary(checklist.items)}</span>
            {checklist.steamLevel !== null && (
              <span className="tabular-nums">Steam level {checklist.steamLevel}</span>
            )}
          </p>
          <ul aria-label="Account checks">
            {checklist.items.map((item) => (
              <CheckRow key={item.id} item={item} />
            ))}
          </ul>
          {checklist.credentialChanges.length > 0 && (
            <div className="flex flex-col gap-1 border-t border-divider pt-3">
              <h3 className="text-[13px] font-semibold">Sign-in changes seen by Steam</h3>
              <ul aria-label="Sign-in changes" className="text-[13px] text-muted-foreground">
                {checklist.credentialChanges.map((change) => (
                  <li key={change.kind}>
                    {credentialChangeLabel(change)}{" "}
                    <time dateTime={isoOf(change.at)}>
                      {formatRelativeTime(isoOf(change.at), now)}
                    </time>
                  </li>
                ))}
              </ul>
            </div>
          )}
          <p className="text-[13px] text-muted-foreground">
            Read when the account logs on; a password or email change also sends a notification.
          </p>
        </>
      )}
    </InsightCard>
  );
}

function NameForm({
  username,
  profile,
}: {
  username: string;
  profile: Profile;
}): React.JSX.Element {
  const [name, setName] = useState(profile.personaName ?? "");
  const [saving, setSaving] = useState(false);
  const [message, setMessage] = useState<string | null>(null);
  const error = personaNameError(name, profile.personaName);

  async function save(): Promise<void> {
    setSaving(true);
    setMessage(null);
    try {
      await renamePersona(username, name.trim());
      toast("New profile name sent to Steam.");
      setMessage("Sent — the name changes once Steam confirms it.");
    } catch (failure) {
      const result = insightFailureOf(failure);
      setMessage(result.kind === "not-running" ? "Start the account first." : result.message);
    } finally {
      setSaving(false);
    }
  }

  return (
    <form
      className="flex flex-col gap-1.5"
      onSubmit={(event) => {
        event.preventDefault();
        if (error === null) void save();
      }}
    >
      <Label htmlFor="persona-name" className="text-[13px]">
        Profile name
      </Label>
      <div className="flex items-center gap-2">
        <Input
          id="persona-name"
          value={name}
          autoComplete="off"
          spellCheck={false}
          aria-invalid={error !== null && name !== (profile.personaName ?? "")}
          aria-describedby="persona-name-status"
          className="h-8"
          onChange={(event) => {
            setName(event.target.value);
          }}
        />
        <Button size="sm" type="submit" disabled={error !== null} pending={saving}>
          Rename
        </Button>
      </div>
      <p
        id="persona-name-status"
        role="status"
        className="text-[13px] text-muted-foreground empty:hidden"
      >
        {message ?? (name.trim() === (profile.personaName ?? "") ? null : error)}
      </p>
    </form>
  );
}

function OnlineStatusField({ account }: { account: Account }): React.JSX.Element {
  const [saving, setSaving] = useState(false);

  async function change(status: OnlineStatus): Promise<void> {
    setSaving(true);
    try {
      await updateAccount(account.username, { onlineStatus: status });
      toast("Online status saved.");
    } catch (failure) {
      toast(failure instanceof Error ? failure.message : "Request failed");
    } finally {
      setSaving(false);
    }
  }

  return (
    <div className="flex flex-col gap-1.5">
      <Label htmlFor="online-status" className="text-[13px]">
        Online status shown to friends
      </Label>
      <select
        id="online-status"
        value={account.onlineStatus}
        disabled={saving}
        aria-busy={saving}
        onChange={(event) => {
          const next = event.target.value;
          if (isOnlineStatus(next)) void change(next);
        }}
        className={SELECT_CLASS}
      >
        {ONLINE_STATUS_OPTIONS.map((option) => (
          <option key={option.value} value={option.value}>
            {option.label}
          </option>
        ))}
      </select>
      <p className="text-[13px] text-muted-foreground">
        The game stays announced whatever the status.
      </p>
    </div>
  );
}

function ProfileCard({ account }: { account: Account }): React.JSX.Element {
  const load = useInsight(account.username, getProfile);
  const canRename = useCan("editProfile");

  return (
    <InsightCard id="account-profile-heading" title="Steam profile" icon={<UserPen />} load={load}>
      {(profile) => (
        <>
          {canRename ? (
            <NameForm username={account.username} profile={profile} />
          ) : (
            <p className="text-sm">
              <span className="text-muted-foreground">Profile name </span>
              {profile.personaName ?? "Unknown"}
            </p>
          )}
          <OnlineStatusField account={account} />
          <div className="flex flex-col gap-1.5 border-t border-divider pt-3">
            <h3 className="text-[13px] font-semibold">Privacy</h3>
            {profile.privacy ? (
              <dl className="grid grid-cols-[auto_1fr] gap-x-6 gap-y-1 text-[13px]">
                {PRIVACY_PARTS.map((part) => (
                  <div key={part.key} className="contents">
                    <dt className="text-muted-foreground">{part.label}</dt>
                    <dd>{privacyText(profile.privacy?.[part.key] ?? "unknown")}</dd>
                  </div>
                ))}
              </dl>
            ) : (
              <p className="text-[13px] text-muted-foreground">Steam did not answer for privacy.</p>
            )}
            <p className="flex flex-wrap gap-x-4 gap-y-1">
              <ExternalSteamLink href={STEAM_PRIVACY_URL}>
                Change privacy on Steam
              </ExternalSteamLink>
              <ExternalSteamLink href={STEAM_AVATAR_URL}>Change avatar on Steam</ExternalSteamLink>
            </p>
          </div>
        </>
      )}
    </InsightCard>
  );
}

function LinksCard({
  account,
  onRelink,
}: {
  account: Account;
  onRelink: () => void;
}): React.JSX.Element {
  const load = useInsight(account.username, getLinkHistory);
  const reason = relinkReason(account);
  const canLink = useCan("linkAccounts");
  const now = new Date();

  return (
    <InsightCard id="account-links-heading" title="Linking" icon={<History />} load={load}>
      {(events) => (
        <>
          <div className="flex flex-wrap items-center justify-between gap-3">
            <p className={cn("text-[13px]", reason ? "font-semibold" : "text-muted-foreground")}>
              {reason ?? "Its sign-in is fine."}
            </p>
            {canLink && (
              <Button size="sm" variant="outline" onClick={onRelink}>
                <QrCode /> Re-link
              </Button>
            )}
          </div>
          {events.length === 0 ? (
            <p className="text-[13px] text-muted-foreground">
              No QR link recorded yet: links made before this history existed are not listed.
            </p>
          ) : (
            <ol aria-label="Link history">
              {events.map((event) => (
                <li
                  key={`${event.kind}-${String(event.at)}`}
                  className="flex flex-wrap items-baseline justify-between gap-x-3 border-b border-divider py-2 text-sm last:border-b-0"
                >
                  <span>
                    {linkEventLabel(event)}{" "}
                    <time dateTime={isoOf(event.at)} className="text-muted-foreground">
                      {formatRelativeTime(isoOf(event.at), now)}
                    </time>
                  </span>
                  {event.tokenExpiresAt !== null && (
                    <span className="text-[13px] text-muted-foreground">
                      {tokenExpiryText(event.tokenExpiresAt, now.getTime())}
                    </span>
                  )}
                </li>
              ))}
            </ol>
          )}
        </>
      )}
    </InsightCard>
  );
}

/**
 * Checking and managing the account: what to fix on Steam, its profile, and its
 * QR links. Mounted only while the tab is open; each card loads and fails on its own.
 */
export function AccountTab({
  account,
  onRelink,
}: {
  account: Account;
  onRelink: () => void;
}): React.JSX.Element {
  return (
    <div className="grid gap-4 lg:grid-cols-2 lg:items-start">
      <ChecklistCard username={account.username} />
      <div className="flex flex-col gap-4">
        <ProfileCard account={account} />
        <LinksCard account={account} onRelink={onRelink} />
      </div>
    </div>
  );
}
