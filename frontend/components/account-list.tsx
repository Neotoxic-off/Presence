"use client";

import Link from "next/link";
import { EllipsisVertical, Gamepad2, Play, QrCode, Settings, Square, Trash2 } from "lucide-react";

import { deleteAccount, startAccount, stopAccount, type Account } from "@/lib/api";
import { GameNames, StatusAvatar, sortAccounts } from "@/components/accounts-table";
import { StatusLabel } from "@/components/status-label";
import { TokenPill } from "@/components/token-pill";
import { Button } from "@/components/ui/button";
import { Menu, MenuItem, MenuSeparator } from "@/components/ui/menu";

interface AccountActions {
  onPickGames: (account: Account) => void;
  onSettings: (account: Account) => void;
  onRelink: (account: Account) => void;
  onError: (message: string) => void;
}

function RowActions({
  account,
  onPickGames,
  onSettings,
  onRelink,
  onError,
}: AccountActions & { account: Account }): React.JSX.Element {
  const running = account.status !== "Stopped" && account.status !== "Error";

  // The SSE stream picks up the state change; nothing to refresh here.
  async function run(action: () => Promise<void>): Promise<void> {
    try {
      await action();
    } catch (err) {
      onError(err instanceof Error ? err.message : "Request failed");
    }
  }

  return (
    <div className="flex items-center gap-1.5">
      {running ? (
        <Button
          size="sm"
          variant="outline"
          aria-label={`Stop ${account.username}`}
          onClick={() => void run(() => stopAccount(account.username))}
        >
          <Square /> Stop
        </Button>
      ) : account.appId === 0 ? (
        <Button
          size="sm"
          aria-label={`Pick games for ${account.username}`}
          onClick={() => {
            onPickGames(account);
          }}
        >
          <Gamepad2 /> Pick games
        </Button>
      ) : (
        <Button
          size="sm"
          aria-label={`Start ${account.username}`}
          onClick={() => void run(() => startAccount(account.username))}
        >
          <Play /> Start
        </Button>
      )}
      <Menu
        trigger={(triggerProps) => (
          <Button
            size="icon"
            variant="ghost"
            aria-label={`More actions for ${account.username}`}
            {...triggerProps}
          >
            <EllipsisVertical />
          </Button>
        )}
      >
        <MenuItem
          onClick={() => {
            onPickGames(account);
          }}
        >
          <Gamepad2 /> Pick games
        </MenuItem>
        <MenuItem
          onClick={() => {
            onSettings(account);
          }}
        >
          <Settings /> Settings
        </MenuItem>
        <MenuItem
          onClick={() => {
            onRelink(account);
          }}
        >
          <QrCode /> Re-link with QR
        </MenuItem>
        <MenuSeparator />
        <MenuItem
          destructive
          onClick={() => {
            if (window.confirm(`Delete '${account.username}'? Its stored token is removed too.`)) {
              void run(() => deleteAccount(account.username));
            }
          }}
        >
          <Trash2 /> Delete
        </MenuItem>
      </Menu>
    </div>
  );
}

function AccountRow({
  account,
  ...actions
}: AccountActions & { account: Account }): React.JSX.Element {
  return (
    <li className="flex flex-wrap items-center gap-x-4 gap-y-2 border-b border-divider px-3.5 py-2.5 last:border-b-0">
      <div className="flex min-w-[12rem] flex-1 items-center gap-2.5">
        <StatusAvatar account={account} />
        <div className="min-w-0">
          <Link
            href={`/accounts/${encodeURIComponent(account.username)}`}
            className="block truncate font-medium hover:underline"
          >
            {account.personaName ?? account.username}
          </Link>
          <div className="flex flex-wrap items-center gap-x-2 text-xs text-muted-foreground">
            <span className="truncate font-mono">{account.username}</span>
            <TokenPill account={account} className="gap-1 text-xs [&_svg]:size-3" />
          </div>
        </div>
      </div>
      <div className="w-40 min-w-0">
        <StatusLabel status={account.status} />
        {account.lastError && (
          <p className="truncate text-xs text-destructive" title={account.lastError}>
            {account.lastError}
          </p>
        )}
      </div>
      <div className="w-48 min-w-0 truncate text-[13px]">
        {account.appId === 0 ? (
          <span className="text-muted-foreground">No game yet</span>
        ) : (
          <GameNames account={account} />
        )}
      </div>
      <RowActions account={account} {...actions} />
    </li>
  );
}

interface AccountListProps extends AccountActions {
  accounts: Account[] | null;
}

/** The Manage page's account list: one compact row per account with its actions. */
export function AccountList({ accounts, ...actions }: AccountListProps): React.JSX.Element {
  if (accounts === null) {
    return (
      <div className="h-[52px] rounded-lg border border-border bg-card motion-safe:animate-pulse" />
    );
  }
  if (accounts.length === 0) {
    return (
      <p className="rounded-lg border border-border bg-card px-3.5 py-8 text-center text-[13px] text-muted-foreground">
        No accounts yet. Use Add account and scan the code with the Steam app.
      </p>
    );
  }

  return (
    <ul aria-label="Accounts" className="rounded-lg border border-border bg-card">
      {sortAccounts(accounts).map((account) => (
        <AccountRow key={account.username} account={account} {...actions} />
      ))}
    </ul>
  );
}
