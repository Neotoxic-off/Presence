"use client";

import Link from "next/link";
import { Moon } from "lucide-react";

import { type Account, type AccountStatus } from "@/lib/api";
import { dropsLeft, goalPercent, todayMinutes } from "@/lib/account-summary";
import { cn } from "@/lib/utils";
import { formatHours } from "@/lib/format";
import { GameCapsule } from "@/components/game-capsule";
import { HealthPills } from "@/components/health-pills";
import { PersonaPill } from "@/components/persona-pill";
import { PlayerAvatar } from "@/components/player-avatar";
import { StatusLabel, statusRingClass } from "@/components/status-label";
import { TokenPill } from "@/components/token-pill";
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
          className={cn("h-1 rounded-sm", percent >= 100 ? "bg-foreground" : "bg-meter")}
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

/** Dashboard view: monitoring only, the actions live on the Manage page. */
export function AccountsTable({ accounts }: { accounts: Account[] | null }): React.JSX.Element {
  const columns = COLUMNS.length;
  const now = new Date();

  return (
    <section aria-labelledby="accounts-heading" className="flex flex-col gap-2.5">
      <h2 id="accounts-heading" className="shelf-title">
        Account details
        {accounts !== null && accounts.length > 0 && (
          <span className="ml-1.5 font-normal text-muted-foreground">{accounts.length}</span>
        )}
      </h2>
      {/* A data table scrolls sideways on a phone; browsers make such a scroller keyboard-focusable. */}
      <div role="region" aria-labelledby="accounts-heading" className="overflow-x-auto rounded-lg">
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
              <SkeletonRows columns={columns} />
            ) : accounts.length === 0 ? (
              <TableRow>
                <TableCell colSpan={columns} className="py-8 text-center text-muted-foreground">
                  No accounts yet. Add one from Manage to get started.
                </TableCell>
              </TableRow>
            ) : (
              sortAccounts(accounts).map((account) => {
                const today = todayMinutes(account, now);
                return (
                  <TableRow key={account.username}>
                    <TableRowHeader>
                      <AccountCell account={account} />
                    </TableRowHeader>
                    <TableCell>
                      <StatusLabel status={account.status} />
                      {account.lastError && (
                        <p
                          className="mt-0.5 truncate text-xs text-destructive"
                          title={account.lastError}
                        >
                          {account.lastError}
                        </p>
                      )}
                    </TableCell>
                    <TableCell>
                      <GamesCell account={account} />
                    </TableCell>
                    <TableCell
                      className={cn(
                        "text-right tabular-nums",
                        today === 0 && "text-muted-foreground",
                      )}
                    >
                      {formatHours(today)}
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
              })
            )}
          </TableBody>
        </Table>
      </div>
    </section>
  );
}
