import { ExternalLink, Inbox } from "lucide-react";

import { pendingEntries, pendingSummary, pendingTotal, type PendingCounts } from "@/lib/activity";
import { cn } from "@/lib/utils";
import { Pill } from "@/components/ui/pill";

/** Accounts-table chip: how many things wait on Steam; the account page links to each. */
export function PendingBadge({
  counts,
  className,
}: {
  counts: PendingCounts | undefined;
  className?: string;
}): React.JSX.Element | null {
  const total = counts ? pendingTotal(counts) : 0;
  if (!counts || total === 0) {
    return null;
  }
  const summary = pendingSummary(counts);

  return (
    <span
      title={`Waiting on Steam: ${summary}`}
      className={cn(
        "inline-flex shrink-0 items-center gap-1 rounded-full bg-secondary px-2 py-px text-[11px] font-medium whitespace-nowrap text-foreground tabular-nums [&_svg]:size-3",
        className,
      )}
    >
      <Inbox aria-hidden />
      {total}
      <span className="sr-only"> waiting on Steam: {summary}</span>
    </span>
  );
}

/** Account-page facts: one pill per kind of pending item, each opening its Steam page. */
export function PendingPills({
  counts,
}: {
  counts: PendingCounts | undefined;
}): React.JSX.Element | null {
  const entries = counts ? pendingEntries(counts) : [];
  if (entries.length === 0) {
    return null;
  }

  return (
    <ul aria-label="Waiting on Steam" className="contents">
      {entries.map((entry) => (
        <li key={entry.kind} className="contents">
          {entry.href ? (
            <a
              href={entry.href}
              target="_blank"
              rel="noreferrer"
              className="group inline-flex items-center rounded-sm focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-ring"
            >
              <Pill
                tone={entry.kind === "unread" ? "muted" : "neutral"}
                icon={<Inbox />}
                className="group-hover:underline"
              >
                {entry.label}
                <ExternalLink aria-hidden className="text-muted-foreground" />
                <span className="sr-only"> (opens Steam)</span>
              </Pill>
            </a>
          ) : (
            <Pill
              tone={entry.kind === "unread" ? "muted" : "neutral"}
              icon={<Inbox />}
              title={entry.kind === "confirmations" ? "Confirm in the Steam Mobile app" : undefined}
            >
              {entry.label}
            </Pill>
          )}
        </li>
      ))}
    </ul>
  );
}
