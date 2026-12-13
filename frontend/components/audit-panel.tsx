"use client";

import { useEffect, useState } from "react";
import { ChevronLeft, ChevronRight } from "lucide-react";

import { listAccounts, listUsers } from "@/lib/api";
import {
  actionLabel,
  actorSuffix,
  type AuditEntry,
  type AuditPage,
  describeAction,
  getAudit,
  hasNextPage,
  resultLabel,
} from "@/lib/audit";
import type { User } from "@/lib/users";
import { cn } from "@/lib/utils";
import { Button } from "@/components/ui/button";
import { EmptyState } from "@/components/ui/empty-state";
import { InfoTip } from "@/components/ui/info-tip";
import { Label } from "@/components/ui/label";
import { RelativeTime } from "@/components/ui/relative-time";
import { Select } from "@/components/ui/select";
import {
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableHeader,
  TableRow,
} from "@/components/ui/table";
import { SettingsSection } from "@/components/settings-section";

function messageOf(err: unknown): string {
  return err instanceof Error ? err.message : "Request failed";
}

interface FilterSelectProps {
  id: string;
  label: string;
  value: string;
  options: readonly { value: string; label: string }[];
  onChange: (value: string) => void;
}

function FilterSelect({
  id,
  label,
  value,
  options,
  onChange,
}: FilterSelectProps): React.JSX.Element {
  return (
    <div className="flex flex-col gap-2">
      <Label htmlFor={id}>{label}</Label>
      <Select
        id={id}
        value={value}
        onChange={(event) => {
          onChange(event.target.value);
        }}
      >
        <option value="">Everyone</option>
        {options.map((option) => (
          <option key={option.value} value={option.value}>
            {option.label}
          </option>
        ))}
      </Select>
    </div>
  );
}

const HEAD = "px-3.5";
const CELL = "px-3.5 py-2.5";

interface AuditTableProps {
  readonly entries: readonly AuditEntry[];
  readonly now: Date;
  /** False on an account's own page, where every entry is that account. */
  readonly showAccount: boolean;
  readonly userName: (id: string) => string | undefined;
}

/** Time, who, what, on which account and how it ended; the raw request on hover of the action. */
function AuditTable({ entries, now, showAccount, userName }: AuditTableProps): React.JSX.Element {
  return (
    // A data table scrolls sideways on a narrow screen; browsers make such a scroller keyboard-focusable.
    <div role="region" aria-label="Audit entries" className="overflow-x-auto">
      <Table className="min-w-[640px] table-fixed">
        <TableHeader>
          <TableRow>
            <TableHead scope="col" className={cn(HEAD, "w-[120px]")}>
              Time
            </TableHead>
            <TableHead scope="col" className={cn(HEAD, "w-[220px]")}>
              Who
            </TableHead>
            <TableHead scope="col" className={HEAD}>
              Action
            </TableHead>
            {showAccount && (
              <TableHead scope="col" className={cn(HEAD, "w-[150px]")}>
                Account
              </TableHead>
            )}
            <TableHead scope="col" className={cn(HEAD, "w-[110px] text-right")}>
              Result
            </TableHead>
          </TableRow>
        </TableHeader>
        <TableBody>
          {entries.map((entry, index) => {
            const suffix = actorSuffix(entry);
            return (
              // Entries have no id: time, route and actor together are unique enough for a key.
              <TableRow key={`${entry.time}-${entry.route}-${entry.userId}-${String(index)}`}>
                <TableCell className={cn(CELL, "text-muted-foreground tabular-nums")}>
                  <RelativeTime iso={entry.time} now={now} />
                </TableCell>
                <TableCell className={cn(CELL, "truncate")}>
                  <span className="font-medium">{entry.username}</span>
                  {suffix && <span className="text-muted-foreground"> · {suffix}</span>}
                </TableCell>
                <TableCell className={cn(CELL, "truncate")} title={actionLabel(entry)}>
                  {describeAction(entry, userName)}
                </TableCell>
                {showAccount && (
                  <TableCell className={cn(CELL, "truncate text-muted-foreground")}>
                    {entry.account}
                  </TableCell>
                )}
                <TableCell
                  className={cn(
                    CELL,
                    "text-right tabular-nums",
                    entry.status >= 400 ? "font-medium text-destructive" : "text-muted-foreground",
                  )}
                >
                  {resultLabel(entry.status)}
                </TableCell>
              </TableRow>
            );
          })}
        </TableBody>
      </Table>
    </div>
  );
}

/**
 * The audit trail, newest first, one line per write or sign-in. Admin only.
 * With `account`, only that Steam account's entries and no account filter.
 */
export function AuditPanel({ account }: { account?: string }): React.JSX.Element {
  const now = new Date();
  const [users, setUsers] = useState<User[]>([]);
  const [accounts, setAccounts] = useState<string[]>([]);
  const [user, setUser] = useState("");
  const [accountFilter, setAccountFilter] = useState("");
  const [page, setPage] = useState(1);
  const [result, setResult] = useState<AuditPage | null>(null);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    let cancelled = false;
    Promise.all([listUsers(), account === undefined ? listAccounts() : Promise.resolve([])]).then(
      ([userList, accountList]) => {
        if (cancelled) return;
        setUsers(userList);
        setAccounts(accountList.map((entry) => entry.username));
      },
      (err: unknown) => {
        if (!cancelled) setError(messageOf(err));
      },
    );
    return (): void => {
      cancelled = true;
    };
  }, [account]);

  useEffect(() => {
    let cancelled = false;
    getAudit({ user, account: account ?? accountFilter, page }).then(
      (next) => {
        if (cancelled) return;
        setResult(next);
        setError(null);
      },
      (err: unknown) => {
        if (!cancelled) setError(messageOf(err));
      },
    );
    return (): void => {
      cancelled = true;
    };
  }, [user, account, accountFilter, page]);

  const userNames = new Map(users.map((entry) => [entry.id, entry.username]));

  const content = (
    <>
      <div className="flex flex-wrap items-end gap-3">
        <FilterSelect
          id={`audit-user-${account ?? "all"}`}
          label="User"
          value={user}
          options={users.map((entry) => ({ value: entry.id, label: entry.username }))}
          onChange={(value) => {
            setUser(value);
            setPage(1);
          }}
        />
        {account === undefined && (
          <FilterSelect
            id="audit-account"
            label="Account"
            value={accountFilter}
            options={accounts.map((name) => ({ value: name, label: name }))}
            onChange={(value) => {
              setAccountFilter(value);
              setPage(1);
            }}
          />
        )}
      </div>
      {error && <p className="text-[13px] text-destructive">{error}</p>}
      {result?.entries.length === 0 && <EmptyState>Nothing recorded.</EmptyState>}
      {result && result.entries.length > 0 && (
        <AuditTable
          entries={result.entries}
          now={now}
          showAccount={account === undefined}
          userName={(id) => userNames.get(id)}
        />
      )}
      {result && (page > 1 || hasNextPage(result)) && (
        <div className="flex items-center justify-end gap-2">
          <Button
            size="sm"
            variant="outline"
            disabled={page === 1}
            onClick={() => {
              setPage(page - 1);
            }}
          >
            <ChevronLeft aria-hidden /> Newer
          </Button>
          <Button
            size="sm"
            variant="outline"
            disabled={!hasNextPage(result)}
            onClick={() => {
              setPage(page + 1);
            }}
          >
            Older <ChevronRight aria-hidden />
          </Button>
        </div>
      )}
    </>
  );

  // On an account's page the section around it already carries the heading.
  if (account !== undefined) {
    return <div className="flex flex-col gap-4">{content}</div>;
  }

  return (
    <SettingsSection
      title="Audit"
      description={
        <>
          Changes and sign-ins of the last 90 days.
          <InfoTip label="About the audit log">
            Each entry says when, who (role, and the token for a script), what, on which account,
            and the result. Hover an action for the raw request.
          </InfoTip>
        </>
      }
    >
      <div className="flex flex-col gap-4">{content}</div>
    </SettingsSection>
  );
}
