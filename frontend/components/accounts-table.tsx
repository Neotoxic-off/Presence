"use client";

import { Pencil, Play, Square, Trash2 } from "lucide-react";

import {
  deleteAccount,
  startAccount,
  stopAccount,
  type Account,
  type AccountStatus,
} from "@/lib/api";
import { cn } from "@/lib/utils";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Card, CardContent, CardHeader, CardTitle } from "@/components/ui/card";

const STATUS_VARIANTS: Record<
  AccountStatus,
  "default" | "success" | "warning" | "destructive" | "muted"
> = {
  InGame: "default",
  Connecting: "warning",
  Authenticating: "warning",
  Error: "destructive",
  Stopped: "muted",
};

const STATUS_LABELS: Record<AccountStatus, string> = {
  InGame: "In-Game",
  Connecting: "Connecting",
  Authenticating: "Authenticating",
  Error: "Error",
  Stopped: "Stopped",
};

const STATUS_DOTS: Record<AccountStatus, string> = {
  InGame: "bg-primary pulse-dot",
  Connecting: "bg-warning",
  Authenticating: "bg-warning",
  Error: "bg-destructive",
  Stopped: "bg-muted-foreground/40",
};

interface AccountsTableProps {
  accounts: Account[];
  onEdit: (account: Account) => void;
  onError: (message: string) => void;
}

export function AccountsTable({ accounts, onEdit, onError }: AccountsTableProps) {
  // The SSE stream picks up the state change; nothing to refresh here.
  async function run(action: () => Promise<void>) {
    try {
      await action();
    } catch (err) {
      onError(err instanceof Error ? err.message : "Request failed");
    }
  }

  function handleDelete(account: Account) {
    if (window.confirm(`Delete '${account.username}'? Its stored token is removed too.`)) {
      void run(() => deleteAccount(account.username));
    }
  }

  return (
    <Card>
      <CardHeader className="pb-4">
        <CardTitle className="text-[11px] font-semibold uppercase tracking-[0.25em] text-muted-foreground">
          Accounts
        </CardTitle>
      </CardHeader>
      <CardContent className="p-0">
        {accounts.length === 0 ? (
          <p className="px-6 pb-6 text-sm text-muted-foreground">
            No accounts yet. Add one above to get started.
          </p>
        ) : (
          <ul className="divide-y divide-border/70 border-t border-border/70">
            {accounts.map((account) => {
              const inGame = account.status === "InGame";
              const running =
                account.status !== "Stopped" && account.status !== "Error";

              return (
                <li
                  key={account.username}
                  className={cn(
                    "relative flex flex-wrap items-center gap-x-6 gap-y-2 px-6 py-4",
                    inGame && "bg-primary/[0.04]",
                  )}
                >
                  {inGame && (
                    <span
                      className="absolute inset-y-0 left-0 w-0.5 bg-primary"
                      aria-hidden
                    />
                  )}

                  <div className="flex min-w-0 flex-1 items-center gap-3">
                    <span
                      className={cn(
                        "size-2 shrink-0 rounded-full",
                        STATUS_DOTS[account.status],
                      )}
                      aria-hidden
                    />
                    <div className="min-w-0">
                      <p className="truncate text-sm font-medium">
                        {account.username}
                      </p>
                      <p className="text-xs text-muted-foreground">
                        App {account.appId}
                        <span className="mx-1.5">·</span>
                        {account.autoStart ? "Auto-start" : "Manual"}
                      </p>
                    </div>
                  </div>

                  <Badge variant={STATUS_VARIANTS[account.status]}>
                    {STATUS_LABELS[account.status]}
                  </Badge>

                  <div className="flex items-center gap-1.5">
                    {running ? (
                      <Button
                        size="icon"
                        variant="secondary"
                        aria-label={`Stop ${account.username}`}
                        title="Stop"
                        onClick={() => void run(() => stopAccount(account.username))}
                      >
                        <Square />
                      </Button>
                    ) : (
                      <Button
                        size="icon"
                        aria-label={`Start ${account.username}`}
                        title="Start"
                        onClick={() => void run(() => startAccount(account.username))}
                      >
                        <Play />
                      </Button>
                    )}
                    <Button
                      size="icon"
                      variant="ghost"
                      aria-label={`Edit ${account.username}`}
                      title="Edit"
                      onClick={() => onEdit(account)}
                    >
                      <Pencil />
                    </Button>
                    <Button
                      size="icon"
                      variant="ghost"
                      aria-label={`Delete ${account.username}`}
                      title="Delete"
                      className="text-muted-foreground hover:bg-destructive/10 hover:text-destructive"
                      onClick={() => handleDelete(account)}
                    >
                      <Trash2 />
                    </Button>
                  </div>

                  {account.lastError && (
                    <p className="w-full pl-5 text-xs text-destructive">
                      {account.lastError}
                    </p>
                  )}
                </li>
              );
            })}
          </ul>
        )}
      </CardContent>
    </Card>
  );
}
