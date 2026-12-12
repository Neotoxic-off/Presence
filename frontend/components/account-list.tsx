"use client";

import Link from "next/link";
import { EllipsisVertical, Gamepad2, Play, QrCode, Settings, Square, Trash2 } from "lucide-react";

import { deleteAccount, type Account } from "@/lib/api";
import { toast } from "@/lib/toast";
import { MOTION_SLOW_MS, useEntrance } from "@/lib/use-entrance";
import { useAccountControl } from "@/lib/use-account-control";
import { GameNames, StatusAvatar, sortAccounts } from "@/components/accounts-table";
import { StatusLabel } from "@/components/status-label";
import { TokenPill } from "@/components/token-pill";
import { Button } from "@/components/ui/button";
import { Menu, MenuItem, MenuSeparator } from "@/components/ui/menu";
import { cn } from "@/lib/utils";

/** The rows' staggered entrance: slow duration plus the longest delay (motion.css). */
const ENTRANCE_MS = MOTION_SLOW_MS + 8 * 45;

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
  const { pending, control } = useAccountControl(account, onError);
  const name = account.personaName ?? account.username;

  // The SSE stream picks up the state change; nothing to refresh here.
  async function remove(): Promise<void> {
    try {
      await deleteAccount(account.username);
      toast(`Deleted ${name}.`);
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
          pending={pending === "stop"}
          onClick={() => {
            control("stop");
          }}
        >
          {pending !== "stop" && <Square />} Stop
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
          pending={pending === "start"}
          onClick={() => {
            control("start");
          }}
        >
          {pending !== "start" && <Play />} Start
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
              void remove();
            }
          }}
        >
          <Trash2 /> Delete
        </MenuItem>
      </Menu>
    </div>
  );
}

function accountHref(account: Account): string {
  return `/accounts/${encodeURIComponent(account.username)}`;
}

function AccountRow({
  account,
  entrance,
  ...actions
}: AccountActions & { account: Account; entrance: number | null }): React.JSX.Element {
  return (
    <li
      className={cn(
        "flex flex-wrap items-center gap-x-4 gap-y-2 border-b border-divider px-3.5 py-2.5 transition-colors duration-fast last:border-b-0 hover:bg-row-hover",
        entrance !== null && "animate-rise",
      )}
      style={entrance === null ? undefined : { "--i": entrance }}
    >
      <div className="flex min-w-[12rem] flex-1 items-center gap-2.5">
        {/* A bigger target for the mouse; keyboard and screen readers use the name's link. */}
        <Link href={accountHref(account)} tabIndex={-1} aria-hidden className="shrink-0">
          <StatusAvatar account={account} />
        </Link>
        <div className="min-w-0">
          <Link href={accountHref(account)} className="block truncate font-medium hover:underline">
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

  return <AccountRows accounts={accounts} {...actions} />;
}

/**
 * The rows rise in once, when the list first shows. A row the sort moves later is
 * re-inserted in the DOM, which would replay its animation, so the class goes after.
 */
function AccountRows({
  accounts,
  ...actions
}: AccountActions & { accounts: Account[] }): React.JSX.Element {
  const entering = useEntrance(ENTRANCE_MS);

  return (
    <ul aria-label="Accounts" className="rounded-lg border border-border bg-card">
      {sortAccounts(accounts).map((account, index) => (
        <AccountRow
          key={account.username}
          account={account}
          entrance={entering ? index : null}
          {...actions}
        />
      ))}
    </ul>
  );
}
