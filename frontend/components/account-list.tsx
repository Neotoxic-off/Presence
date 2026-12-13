"use client";

import { EllipsisVertical, Gamepad2, Play, QrCode, Settings, Square, Trash2 } from "lucide-react";

import { deleteAccount, type Account } from "@/lib/api";
import { useCan } from "@/components/session-gate";
import { toast } from "@/lib/toast";
import { MOTION_SLOW_MS, useEntrance } from "@/lib/use-entrance";
import { useAccountControl } from "@/lib/use-account-control";
import { AccountIdentity, PlayingCell, sortAccounts } from "@/components/accounts-table";
import { Button } from "@/components/ui/button";
import { Menu, MenuItem, MenuSeparator } from "@/components/ui/menu";
import { cn } from "@/lib/utils";

/** A button's words, dropped on a phone where its icon and aria-label carry it. */
const COMPACT_LABEL = "max-sm:sr-only";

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
  const canLink = useCan("linkAccounts");
  const canDelete = useCan("deleteAccounts");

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
          {pending !== "stop" && <Square />} <span className={COMPACT_LABEL}>Stop</span>
        </Button>
      ) : account.appId === 0 ? (
        <Button
          size="sm"
          aria-label={`Pick games for ${account.username}`}
          onClick={() => {
            onPickGames(account);
          }}
        >
          <Gamepad2 /> <span className={COMPACT_LABEL}>Pick games</span>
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
          {pending !== "start" && <Play />} <span className={COMPACT_LABEL}>Start</span>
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
        {canLink && (
          <MenuItem
            onClick={() => {
              onRelink(account);
            }}
          >
            <QrCode /> Re-link with QR
          </MenuItem>
        )}
        {canDelete && (
          <>
            <MenuSeparator />
            <MenuItem
              destructive
              onClick={() => {
                if (
                  window.confirm(`Delete '${account.username}'? Its stored token is removed too.`)
                ) {
                  void remove();
                }
              }}
            >
              <Trash2 /> Delete
            </MenuItem>
          </>
        )}
      </Menu>
    </div>
  );
}

function AccountRow({
  account,
  entrance,
  now,
  ...actions
}: AccountActions & { account: Account; entrance: number | null; now: Date }): React.JSX.Element {
  return (
    <li
      className={cn(
        "group/row relative flex items-center gap-3 border-b border-divider px-4 py-3 transition-colors duration-fast last:border-b-0 hover:bg-row-hover",
        entrance !== null && "animate-rise",
      )}
      style={entrance === null ? undefined : { "--i": entrance }}
    >
      <AccountIdentity account={account} now={now} className="flex-1" />
      <div className="hidden min-w-0 flex-1 md:block">
        <PlayingCell account={account} />
      </div>
      {/* Positioned, so the buttons sit above the name's row-wide link. */}
      <div className="relative shrink-0 sm:pl-3">
        <RowActions account={account} {...actions} />
      </div>
    </li>
  );
}

interface AccountListProps extends AccountActions {
  accounts: Account[] | null;
}

/** The Accounts page's list: one compact row per account with its actions. */
export function AccountList({ accounts, ...actions }: AccountListProps): React.JSX.Element {
  if (accounts === null) {
    return (
      <div className="h-[61px] rounded-lg border border-border bg-card motion-safe:animate-pulse" />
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
  const now = new Date();

  return (
    <ul aria-label="Accounts" className="rounded-lg border border-border bg-card">
      {sortAccounts(accounts).map((account, index) => (
        <AccountRow
          key={account.username}
          account={account}
          entrance={entering ? index : null}
          now={now}
          {...actions}
        />
      ))}
    </ul>
  );
}
