"use client";

import { use } from "react";
import Link from "next/link";
import { ChevronRight, ListChecks, QrCode, TriangleAlert } from "lucide-react";

import { type Account, type AccountStatus } from "@/lib/api";
import {
  displayName,
  dropsChipLabel,
  problemLabel,
  showsUsername,
  statusLine,
} from "@/lib/account-row";
import { goalPercent, todayMinutes } from "@/lib/account-summary";
import { checklistBadge } from "@/lib/account-tools";
import { cn } from "@/lib/utils";
import { formatHours } from "@/lib/format";
import { MOTION_BASE_MS, MOTION_SLOW_MS, useEntrance } from "@/lib/use-entrance";
import { PendingContext, usePending } from "@/lib/use-pending";
import { GameCapsule } from "@/components/game-capsule";
import { PendingBadge } from "@/components/pending-items";
import { PlayerAvatar } from "@/components/player-avatar";
import { StatusLabel, statusRingClass } from "@/components/status-label";
import { Button } from "@/components/ui/button";
import {
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableHeader,
  TableRow,
  TableRowHeader,
} from "@/components/ui/table";

/* Active accounts first, problems surfaced before idle ones. */
const STATUS_ORDER: Record<AccountStatus, number> = {
  InGame: 0,
  Connecting: 1,
  Authenticating: 1,
  PlayingElsewhere: 2,
  InUseElsewhere: 2,
  Paused: 3,
  Error: 4,
  Stopped: 5,
};

const COLUMNS = [
  { label: "Account", className: "w-[32%]" },
  { label: "Playing", className: "w-[32%]" },
  { label: "Today", className: "w-[10%] text-right" },
  { label: "Total", className: "w-[10%] text-right" },
  { label: "Goal", className: "w-[16%] pl-6" },
] as const;

/** Header labels: small and quiet, so the rows carry the weight. */
const HEAD = "px-4 py-2.5 text-xs font-medium tracking-wide uppercase";

/** Body cells: the same paddings everywhere, about 60 px rows with the avatar. */
const CELL = "px-4 py-3";

/**
 * The name's link covers its whole row or card (positioned ancestor), so a click
 * anywhere opens the account; the focus ring is drawn on that cover.
 */
const STRETCHED_LINK =
  "after:absolute after:inset-0 after:rounded-[inherit] focus-visible:shadow-none focus-visible:outline-none focus-visible:after:outline-2 focus-visible:after:-outline-offset-2 focus-visible:after:outline-ring";

/** Small rounded chip; pastel only for a problem. */
const CHIP =
  "inline-flex shrink-0 items-center gap-1 rounded-full px-2 py-px text-[11px] font-medium whitespace-nowrap tabular-nums [&_svg]:size-3";

export function sortAccounts(accounts: Account[]): Account[] {
  return [...accounts].sort(
    (a, b) =>
      STATUS_ORDER[a.status] - STATUS_ORDER[b.status] ||
      displayName(a).localeCompare(displayName(b)),
  );
}

export function accountHref(account: Account): string {
  return `/accounts/${encodeURIComponent(account.username)}`;
}

function Muted({ children }: { children: React.ReactNode }): React.JSX.Element {
  return <span className="text-[13px] text-muted-foreground">{children}</span>;
}

/** Avatar ringed in its state's colour. */
export function StatusAvatar({ account }: { account: Account }): React.JSX.Element {
  return (
    <span
      className={cn(
        "grid size-9 shrink-0 place-items-center rounded-full p-0.5",
        statusRingClass(account.status),
      )}
    >
      <PlayerAvatar
        username={account.username}
        name={account.personaName}
        className="size-full border-2 border-card"
      />
    </span>
  );
}

/** The announced game and how many more run alongside it. */
export function GameNames({ account }: { account: Account }): React.JSX.Element {
  return (
    <>
      {account.gameName ?? `App ${account.appId}`}
      {account.extraAppIds.length > 0 && (
        <span className="text-muted-foreground"> +{account.extraAppIds.length}</span>
      )}
    </>
  );
}

/**
 * Who the account is and how it is doing: avatar, name (the row's link) and one
 * quiet line with the state and at most one problem chip.
 */
export function AccountIdentity({
  account,
  now,
  className,
}: {
  account: Account;
  now: Date;
  className?: string;
}): React.JSX.Element {
  const problem = problemLabel(account, now.getTime());
  const pending = use(PendingContext).get(account.username.toLowerCase());
  const checks = checklistBadge(account);

  return (
    <div className={cn("flex min-w-0 items-center gap-3", className)}>
      <StatusAvatar account={account} />
      <div className="flex min-w-0 flex-col gap-0.5">
        <div className="flex min-w-0 items-baseline gap-2">
          <Link
            href={accountHref(account)}
            className={cn("truncate font-medium group-hover/row:underline", STRETCHED_LINK)}
          >
            {displayName(account)}
          </Link>
          {showsUsername(account) && (
            <span className="truncate font-mono text-xs text-muted-foreground">
              {account.username}
            </span>
          )}
        </div>
        <div className="flex min-w-0 items-center gap-2">
          <StatusLabel
            status={account.status}
            label={statusLine(account)}
            className="text-xs text-muted-foreground"
          />
          {problem !== null && (
            <span className={cn(CHIP, "bg-warning/15 text-warning")}>
              <TriangleAlert aria-hidden />
              {problem}
            </span>
          )}
          <PendingBadge counts={pending} />
          {checks !== null && (
            <span
              className={cn(CHIP, "bg-secondary text-muted-foreground")}
              title={checks.title}
              aria-label={checks.title}
            >
              <ListChecks aria-hidden />
              {checks.label}
            </span>
          )}
        </div>
      </div>
    </div>
  );
}

/** What the account plays: capsule, name, and the card drops left while farming. */
export function PlayingCell({ account }: { account: Account }): React.JSX.Element {
  if (account.appId === 0) {
    return <Muted>No game yet</Muted>;
  }
  const drops = dropsChipLabel(account);

  return (
    <div className="flex min-w-0 items-center gap-3">
      <GameCapsule key={account.appId} appId={account.appId} className="h-7 w-[74px] shrink-0" />
      <span className="min-w-0 truncate text-[13px]">
        <GameNames account={account} />
      </span>
      {drops !== null && (
        <span className={cn(CHIP, "bg-secondary text-muted-foreground")}>{drops}</span>
      )}
    </div>
  );
}

function GoalCell({ account }: { account: Account }): React.JSX.Element {
  const entering = useEntrance(MOTION_SLOW_MS);
  const percent = goalPercent(account);
  if (percent === null) {
    return <Muted>—</Muted>;
  }

  return (
    <div
      className="flex items-center gap-2.5"
      title={`${percent.toFixed(0)} % of the ${account.goalHours} h goal`}
    >
      <div className="h-1 flex-1 rounded-sm bg-secondary">
        <div
          className={cn(
            "h-1 rounded-sm",
            entering && "animate-fill",
            percent >= 100 ? "bg-foreground" : "bg-meter",
          )}
          style={{ width: `${percent}%` }}
        />
      </div>
      <span className="w-10 text-right text-xs text-muted-foreground tabular-nums">
        {percent.toFixed(0)} %
      </span>
    </div>
  );
}

function SkeletonRows(): React.JSX.Element {
  return (
    <>
      {[0, 1].map((row) => (
        <TableRow key={row} aria-hidden>
          {Array.from({ length: COLUMNS.length + 1 }, (_, column) => (
            <TableCell key={column} className="h-[61px] px-4">
              <div className="h-3 w-3/4 rounded-sm bg-secondary motion-safe:animate-pulse" />
            </TableCell>
          ))}
        </TableRow>
      ))}
    </>
  );
}

/** Today's hours; keyed on the shown value, so they tick in only when it changes. */
function TodayHours({ minutes }: { minutes: number }): React.JSX.Element {
  const today = formatHours(minutes);
  const ticking = useEntrance(MOTION_BASE_MS, today);
  return (
    <span key={today} className={cn("inline-block tabular-nums", ticking && "animate-tick")}>
      {today}
    </span>
  );
}

/** A muted chevron that says the row opens something. */
function OpenHint(): React.JSX.Element {
  return (
    <ChevronRight
      aria-hidden
      className="size-4 shrink-0 text-muted-foreground transition-colors group-hover/row:text-foreground"
    />
  );
}

function AccountRow({ account, now }: { account: Account; now: Date }): React.JSX.Element {
  const today = todayMinutes(account, now);
  return (
    <TableRow className="relative">
      <TableRowHeader className={CELL}>
        <AccountIdentity account={account} now={now} />
      </TableRowHeader>
      <TableCell className={CELL}>
        <PlayingCell account={account} />
      </TableCell>
      <TableCell
        className={cn(CELL, "text-right text-[13px]", today === 0 && "text-muted-foreground")}
      >
        <TodayHours minutes={today} />
      </TableCell>
      <TableCell className={cn(CELL, "text-right text-[13px] tabular-nums")}>
        {formatHours(account.emulatedMinutes)}
      </TableCell>
      <TableCell className={cn(CELL, "pl-6")}>
        <GoalCell account={account} />
      </TableCell>
      <TableCell className={cn(CELL, "pl-0")}>
        <OpenHint />
      </TableCell>
    </TableRow>
  );
}

/** Under `sm`, a card per account: who and how, then its game and hours on one line. */
function AccountCard({ account, now }: { account: Account; now: Date }): React.JSX.Element {
  const today = todayMinutes(account, now);
  return (
    <li className="group/row relative flex flex-col gap-2.5 rounded-lg border border-border bg-card p-3 shadow-surface transition-colors hover:bg-row-hover">
      <div className="flex items-center gap-3">
        <AccountIdentity account={account} now={now} className="flex-1" />
        <OpenHint />
      </div>
      <div className="flex items-center justify-between gap-3 border-t border-divider pt-2.5 text-[13px]">
        <span className="min-w-0 truncate">
          {account.appId === 0 ? (
            <span className="text-muted-foreground">No game yet</span>
          ) : (
            <GameNames account={account} />
          )}
        </span>
        <span className="shrink-0 text-muted-foreground tabular-nums">
          <span className={cn(today > 0 && "text-foreground")}>
            <TodayHours minutes={today} />
          </span>{" "}
          today · {formatHours(account.emulatedMinutes)} total
        </span>
      </div>
    </li>
  );
}

function AccountCards({
  accounts,
  now,
}: {
  accounts: Account[] | null;
  now: Date;
}): React.JSX.Element {
  if (accounts === null) {
    return (
      <ul aria-hidden className="flex flex-col gap-2 sm:hidden">
        {[0, 1].map((row) => (
          <li key={row} className="h-[106px] rounded-lg bg-card motion-safe:animate-pulse" />
        ))}
      </ul>
    );
  }
  return (
    <ul aria-labelledby="accounts-heading" className="flex flex-col gap-2 sm:hidden">
      {sortAccounts(accounts).map((account) => (
        <AccountCard key={account.username} account={account} now={now} />
      ))}
    </ul>
  );
}

interface AccountsTableProps {
  accounts: Account[] | null;
  /** Opens the QR sign-in that adds an account. */
  /** Left out for a role that cannot link accounts: the button goes. */
  onAdd?: (() => void) | undefined;
}

/** Dashboard view: monitoring only, the actions live on the Accounts page. */
export function AccountsTable({ accounts, onAdd }: AccountsTableProps): React.JSX.Element {
  const now = new Date();
  const empty = accounts !== null && accounts.length === 0;
  const pending = usePending();

  return (
    <PendingContext value={pending}>
      <section aria-labelledby="accounts-heading" className="flex flex-col gap-2.5">
        <div className="flex flex-wrap items-center justify-between gap-3">
          <h2 id="accounts-heading" className="shelf-title">
            Account details
            {accounts !== null && accounts.length > 0 && (
              <span className="ml-1.5 font-normal text-muted-foreground tabular-nums">
                {accounts.length}
              </span>
            )}
          </h2>
          {/* The screen's one primary action while there is no account yet. */}
          {onAdd && (
            <Button size="sm" variant={empty ? "primary" : "outline"} onClick={onAdd}>
              <QrCode aria-hidden />
              Add account
            </Button>
          )}
        </div>
        {empty ? (
          <p className="rounded-lg border border-border bg-card px-4 py-8 text-center text-muted-foreground">
            No accounts yet. Add one by scanning a QR code with the Steam app.
          </p>
        ) : (
          <>
            <AccountCards accounts={accounts} now={now} />
            {/* A data table scrolls sideways; browsers make such a scroller keyboard-focusable. */}
            <div
              role="region"
              aria-labelledby="accounts-heading"
              className="hidden overflow-x-auto rounded-lg sm:block"
            >
              <Table className="min-w-[760px] table-fixed">
                <TableHeader>
                  <TableRow>
                    {COLUMNS.map((column) => (
                      <TableHead
                        key={column.label}
                        scope="col"
                        className={cn(HEAD, column.className)}
                      >
                        {column.label}
                      </TableHead>
                    ))}
                    <TableHead className={cn(HEAD, "w-10 pl-0")} />
                  </TableRow>
                </TableHeader>
                <TableBody>
                  {accounts === null ? (
                    <SkeletonRows />
                  ) : (
                    sortAccounts(accounts).map((account) => (
                      <AccountRow key={account.username} account={account} now={now} />
                    ))
                  )}
                </TableBody>
              </Table>
            </div>
          </>
        )}
      </section>
    </PendingContext>
  );
}
