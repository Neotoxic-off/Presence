"use client";

import { useEffect, useState } from "react";
import { ChevronLeft, ChevronRight } from "lucide-react";

import { listAccounts, listUsers } from "@/lib/api";
import {
  actionLabel,
  actorLabel,
  type AuditPage,
  getAudit,
  hasNextPage,
  resultLabel,
} from "@/lib/audit";
import type { User } from "@/lib/users";
import { cn } from "@/lib/utils";
import { Button } from "@/components/ui/button";
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from "@/components/ui/card";
import { EmptyState } from "@/components/ui/empty-state";
import { InfoTip } from "@/components/ui/info-tip";
import { Label } from "@/components/ui/label";
import { RelativeTime } from "@/components/ui/relative-time";
import { Select } from "@/components/ui/select";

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

  return (
    <Card>
      <CardHeader className="border-b border-divider px-3.5 py-3">
        <CardTitle>Audit</CardTitle>
        <CardDescription className="flex items-center gap-2">
          Changes and sign-ins of the last 90 days.
          <InfoTip label="About the audit log">
            Each entry says when, who (role, how they signed in), what, on which account, and the
            result.
          </InfoTip>
        </CardDescription>
      </CardHeader>
      <CardContent className="p-0">
        <div className="flex flex-wrap items-end gap-3 px-3.5 py-3">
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
        {error && <p className="px-3.5 py-3 text-[13px] text-destructive">{error}</p>}
        {result?.entries.length === 0 && (
          <EmptyState className="px-3.5 py-3">Nothing recorded.</EmptyState>
        )}
        {result && result.entries.length > 0 && (
          <ul className="divide-y divide-divider border-t border-divider font-mono text-xs">
            {result.entries.map((entry, index) => (
              // Entries have no id: time, route and actor together are unique enough for a key.
              <li
                key={`${entry.time}-${entry.route}-${entry.userId}-${String(index)}`}
                className="flex flex-wrap gap-x-2 px-3.5 py-2"
              >
                <span className="text-muted-foreground">
                  <RelativeTime iso={entry.time} now={now} />
                </span>
                <span>· {actorLabel(entry)}</span>
                <span>· {actionLabel(entry)}</span>
                {entry.account !== null && <span>· {entry.account}</span>}
                <span className={cn(entry.status >= 400 && "text-destructive")}>
                  · {resultLabel(entry.status)}
                </span>
              </li>
            ))}
          </ul>
        )}
        {result && (page > 1 || hasNextPage(result)) && (
          <div className="flex items-center justify-end gap-2 border-t border-divider px-3.5 py-2">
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
      </CardContent>
    </Card>
  );
}
