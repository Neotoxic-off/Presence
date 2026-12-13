"use client";

import {
  CircleCheck,
  CircleHelp,
  ExternalLink,
  History,
  ListChecks,
  QrCode,
  TriangleAlert,
} from "lucide-react";

import type { Account } from "@/lib/api";
import {
  checklistSummary,
  credentialChangeLabel,
  getChecklist,
  getLinkHistory,
  isoOf,
  linkEventLabel,
  relinkReason,
  tokenExpiryText,
  type ChecklistItem,
} from "@/lib/account-tools";
import { isLive } from "@/lib/account-summary";
import { formatRelativeTime } from "@/lib/format";
import { cn } from "@/lib/utils";
import { AuditPanel } from "@/components/audit-panel";
import { useCan } from "@/components/session-gate";
import { InsightCard, useInsight } from "@/components/steam-insight-card";
import { PrivacyCard } from "@/components/steam-progress-cards";
import { SecurityCard } from "@/components/steam-security-card";
import { TitledSection } from "@/components/titled-section";
import { Button } from "@/components/ui/button";

export function ExternalSteamLink({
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
 * What to fix on Steam, how the account is protected, and the QR link Presence
 * runs on. The cards that read the live session remount when it goes live or drops.
 */
export function SecuritySection({
  account,
  onRelink,
}: {
  account: Account;
  onRelink: () => void;
}): React.JSX.Element {
  const canAudit = useCan("readAudit");
  const session = isLive(account.status) ? "live" : "off";

  return (
    <>
      <TitledSection title="Checklist">
        <ChecklistCard username={account.username} />
      </TitledSection>
      <TitledSection title="Steam Guard and devices">
        <SecurityCard key={session} username={account.username} />
      </TitledSection>
      <TitledSection title="Privacy">
        <PrivacyCard key={session} username={account.username} />
      </TitledSection>
      <TitledSection title="Linking">
        <LinksCard account={account} onRelink={onRelink} />
      </TitledSection>
      {canAudit && (
        <TitledSection title="Audit log">
          <AuditPanel account={account.username} />
        </TitledSection>
      )}
    </>
  );
}
