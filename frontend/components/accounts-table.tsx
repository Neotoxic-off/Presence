"use client";

import Link from "next/link";
import { Moon, QrCode } from "lucide-react";

import { type Account, type AccountStatus } from "@/lib/api";
import { dropsLeft, goalPercent, todayMinutes } from "@/lib/account-summary";
import { cn } from "@/lib/utils";
import { formatHours } from "@/lib/format";
import { MOTION_BASE_MS, MOTION_SLOW_MS, useEntrance } from "@/lib/use-entrance";
import { GameCapsule } from "@/components/game-capsule";
import { HealthPills } from "@/components/health-pills";
import { PersonaPill } from "@/components/persona-pill";
import { PlayerAvatar } from "@/components/player-avatar";
import { StatusLabel, statusRingClass } from "@/components/status-label";
import { TokenPill } from "@/components/token-pill";
import { Button } from "@/components/ui/button";
import { Pill } from "@/components/ui/pill";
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
  { label: "Account", className: "w-[17%]" },
  { label: "Status", className: "w-[18%]" },
  { label: "Games", className: "w-[18%]" },
  { label: "Today", className: "w-[7%] text-right" },
  { label: "Total", className: "w-[7%] text-right" },
  { label: "Goal", className: "w-[11%]" },
  { label: "Health", className: "w-[11%]" },
  { label: "Card drops", className: "w-[11%]" },
] as const;

export function sortAccounts(accounts: Account[]): Account[] {
  return [...accounts].sort(
    (a, b) =>
      STATUS_ORDER[a.status] - STATUS_ORDER[b.status] ||
      (a.personaName ?? a.username).localeCompare(b.personaName ?? b.username),
  );
}

function Muted({ children }: { children: React.ReactNode }): React.JSX.Element {
  return <span className="text-[13px] text-muted-foreground">{children}</span>;
}

/** Pills on the account cell's secondary line, sized to it. */
const COMPACT_PILL = "gap-1 text-xs [&_svg]:size-3";

/** The play schedule: a named profile, or the custom daily breaks when set. */
function ProfilePill({ account }: { account: Account }): React.JSX.Element | null {
  if (account.profile === "Custom" && account.humanizeHours <= 0) {
    return null;
  }

  return (
    <Pill tone="muted" icon={<Moon />} className={COMPACT_PILL}>
      {account.profile === "Custom" ? `${account.humanizeHours} h/day` : account.profile}
    </Pill>
  );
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

function AccountCell({ account }: { account: Account }): React.JSX.Element {
  return (
    <div className="flex items-center gap-2.5">
      <StatusAvatar account={account} />
      <div className="min-w-0">
        <Link
          href={`/accounts/${encodeURIComponent(account.username)}`}
          className="block truncate font-medium hover:underline"
        >
          {account.personaName ?? account.username}
        </Link>
        <div className="flex items-center gap-x-2 text-xs leading-tight text-muted-foreground">
          <span className="truncate font-mono">{account.username}</span>
        </div>
        <div className="mt-0.5 flex flex-wrap items-center gap-x-2.5">
          <PersonaPill state={account.personaState} className={COMPACT_PILL} />
          <ProfilePill account={account} />
          <TokenPill account={account} className={COMPACT_PILL} />
        </div>
      </div>
    </div>
  );
}

function GamesCell({ account }: { account: Account }): React.JSX.Element {
  if (account.appId === 0) {
    return <Muted>No game yet</Muted>;
  }

  return (
    <div className="flex items-center gap-2.5">
      <GameCapsule key={account.appId} appId={account.appId} className="h-6 w-16" />
      <span className="min-w-0 truncate">
        <GameNames account={account} />
      </span>
    </div>
  );
}

function GoalCell({ account }: { account: Account }): React.JSX.Element {
  const entering = useEntrance(MOTION_SLOW_MS);
  const percent = goalPercent(account);
  if (percent === null) {
    return <Muted>No goal</Muted>;
  }

  return (
    <div
      className="flex items-center gap-2"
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
      <span className="text-[13px] text-muted-foreground tabular-nums">{percent.toFixed(0)} %</span>
    </div>
  );
}

function CardDropsCell({ account }: { account: Account }): React.JSX.Element {
  if (!account.farmCards) {
    return <Muted>Off</Muted>;
  }
  const drops = dropsLeft(account);
  if (drops === null) {
    return <Muted>Reading…</Muted>;
  }
  return (
    <span className="text-[13px] font-medium tabular-nums">
      {drops === 1 ? "1 drop left" : `${drops} drops left`}
    </span>
  );
}

function SkeletonRows({ columns }: { columns: number }): React.JSX.Element {
  return (
    <>
      {[0, 1].map((row) => (
        <TableRow key={row} aria-hidden>
          {Array.from({ length: columns }, (_, column) => (
            <TableCell key={column}>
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

function AccountRow({ account, now }: { account: Account; now: Date }): React.JSX.Element {
  const today = todayMinutes(account, now);
  return (
    <TableRow>
      <TableRowHeader>
        <AccountCell account={account} />
      </TableRowHeader>
      <TableCell>
        <StatusLabel status={account.status} />
        {account.lastError && (
          <p className="mt-0.5 truncate text-xs text-destructive" title={account.lastError}>
            {account.lastError}
          </p>
        )}
      </TableCell>
      <TableCell>
        <GamesCell account={account} />
      </TableCell>
      <TableCell className={cn("text-right", today === 0 && "text-muted-foreground")}>
        <TodayHours minutes={today} />
      </TableCell>
      <TableCell className="text-right font-semibold tabular-nums">
        {formatHours(account.emulatedMinutes)}
      </TableCell>
      <TableCell>
        <GoalCell account={account} />
      </TableCell>
      <TableCell>
        {account.health ? (
          <div className="flex flex-wrap gap-x-2 gap-y-0.5">
            <HealthPills health={account.health} />
          </div>
        ) : (
          <Muted>—</Muted>
        )}
      </TableCell>
      <TableCell>
        <CardDropsCell account={account} />
      </TableCell>
    </TableRow>
  );
}

/** Under `sm`, a card per account: who, its state, its game and today's hours. */
function AccountCard({ account, now }: { account: Account; now: Date }): React.JSX.Element {
  const today = todayMinutes(account, now);
  return (
    <li className="flex items-center gap-3 rounded-lg border border-border bg-card p-3 shadow-surface">
      <StatusAvatar account={account} />
      <div className="flex min-w-0 flex-1 flex-col gap-0.5">
        <div className="flex items-baseline justify-between gap-3">
          <Link
            href={`/accounts/${encodeURIComponent(account.username)}`}
            className="min-w-0 truncate font-medium hover:underline"
          >
            {account.personaName ?? account.username}
          </Link>
          <span className={cn("shrink-0 text-[13px]", today === 0 && "text-muted-foreground")}>
            <TodayHours minutes={today} /> today
          </span>
        </div>
        <StatusLabel status={account.status} />
        <p className="truncate text-[13px] text-muted-foreground">
          {account.appId === 0 ? "No game yet" : <GameNames account={account} />}
        </p>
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
          <li key={row} className="h-[76px] rounded-lg bg-card motion-safe:animate-pulse" />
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
  onAdd: () => void;
}

/** Dashboard view: monitoring only, the actions live on the Manage page. */
export function AccountsTable({ accounts, onAdd }: AccountsTableProps): React.JSX.Element {
  const now = new Date();
  const empty = accounts !== null && accounts.length === 0;

  return (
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
        <Button size="sm" variant={empty ? "primary" : "outline"} onClick={onAdd}>
          <QrCode aria-hidden />
          Add account
        </Button>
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
            <Table className="min-w-[1000px] table-fixed">
              <TableHeader>
                <TableRow>
                  {COLUMNS.map((column) => (
                    <TableHead key={column.label} scope="col" className={column.className}>
                      {column.label}
                    </TableHead>
                  ))}
                </TableRow>
              </TableHeader>
              <TableBody>
                {accounts === null ? (
                  <SkeletonRows columns={COLUMNS.length} />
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
  );
}
