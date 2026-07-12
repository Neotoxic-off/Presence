"use client";

import Link from "next/link";
import {
  Clock,
  EllipsisVertical,
  Gamepad2,
  Moon,
  Pause,
  Pencil,
  Play,
  Square,
  Trash2,
} from "lucide-react";

import {
  deleteAccount,
  pauseAccount,
  resumeAccount,
  startAccount,
  stopAccount,
  type Account,
  type AccountStatus,
} from "@/lib/api";
import { cn } from "@/lib/utils";
import { formatHours } from "@/lib/format";
import { GameCapsule } from "@/components/game-capsule";
import { PlayerAvatar } from "@/components/player-avatar";
import { Button } from "@/components/ui/button";
import { Card, CardContent, CardHeader, CardTitle } from "@/components/ui/card";
import { Menu, MenuItem, MenuSeparator } from "@/components/ui/menu";
import { Pill } from "@/components/ui/pill";
import { PersonaPill } from "@/components/persona-pill";

const STATUS_LABELS: Record<AccountStatus, string> = {
  InGame: "In-Game",
  Connecting: "Connecting",
  Authenticating: "Authenticating",
  Paused: "Paused — human break",
  PlayingElsewhere: "Playing elsewhere",
  InUseElsewhere: "In use elsewhere",
  Error: "Error",
  Stopped: "Offline",
};

/* Steam friends-list treatment: the avatar frame and the status line
   carry the state color; in-game is green, just like on Steam. */
const STATUS_RINGS: Record<AccountStatus, string> = {
  InGame: "ring-success",
  Connecting: "ring-warning",
  Authenticating: "ring-warning",
  Paused: "ring-muted-foreground/50",
  PlayingElsewhere: "ring-primary",
  InUseElsewhere: "ring-primary",
  Error: "ring-destructive",
  Stopped: "ring-border",
};

const STATUS_TEXT: Record<AccountStatus, string> = {
  InGame: "text-success",
  Connecting: "text-warning",
  Authenticating: "text-warning",
  Paused: "text-muted-foreground",
  PlayingElsewhere: "text-primary",
  InUseElsewhere: "text-primary",
  Error: "text-destructive",
  Stopped: "text-muted-foreground/70",
};

interface AccountsTableProps {
  accounts: Account[] | null;
  onEdit?: (account: Account) => void;
  onError: (message: string) => void;
  // Dashboard view: hide start/stop/edit/delete, keep it monitoring-only.
  readOnly?: boolean;
  emptyHint?: string;
}

export function AccountsTable({
  accounts,
  onEdit,
  onError,
  readOnly = false,
  emptyHint = "No accounts yet. Add one below to get started.",
}: AccountsTableProps) {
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
    <Card className="rise-in">
      <CardHeader className="flex-row items-center justify-between space-y-0 pb-4">
        <CardTitle className="text-[11px] font-semibold uppercase tracking-[0.25em] text-muted-foreground">
          Accounts
        </CardTitle>
        {accounts !== null && accounts.length > 0 && (
          <span className="text-[11px] uppercase tracking-[0.2em] text-muted-foreground/70">
            {accounts.length}
          </span>
        )}
      </CardHeader>
      <CardContent className="p-0">
        {accounts === null ? (
          <ul className="divide-y divide-border/70 border-t border-border/70">
            {[0, 1].map((index) => (
              <li
                key={index}
                className="flex animate-pulse items-center gap-5 px-6 py-4"
              >
                <div className="h-11 w-[116px] rounded-sm bg-secondary/60" />
                <div className="space-y-2">
                  <div className="h-3 w-32 rounded bg-secondary/60" />
                  <div className="h-2.5 w-44 rounded bg-secondary/40" />
                </div>
              </li>
            ))}
          </ul>
        ) : accounts.length === 0 ? (
          <div className="flex flex-col items-center gap-2 px-6 pb-10 pt-6 text-center">
            <span className="size-2 rounded-full bg-muted-foreground/40" aria-hidden />
            <p className="text-sm text-muted-foreground">{emptyHint}</p>
          </div>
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
                    "rise-in relative flex flex-wrap items-center gap-x-5 gap-y-2 px-6 py-4 transition-colors hover:bg-secondary/30",
                    inGame && "bg-success/[0.05]",
                  )}
                >
                  {inGame && (
                    <span
                      className="absolute inset-y-0 left-0 w-0.5 bg-success"
                      aria-hidden
                    />
                  )}

                  <GameCapsule
                    key={account.appId}
                    appId={account.appId}
                    className="h-11 w-[116px]"
                  />

                  <div className="flex min-w-0 flex-1 items-center gap-3">
                    <PlayerAvatar
                      username={account.username}
                      name={account.personaName}
                      className={cn(
                        "size-10 shrink-0 ring-2",
                        STATUS_RINGS[account.status],
                      )}
                    />
                    <div className="min-w-0">
                      <Link
                        href={`/accounts/${encodeURIComponent(account.username)}`}
                        className={cn(
                          "block truncate text-sm font-bold hover:underline",
                          inGame ? "text-success" : "hover:text-primary",
                        )}
                      >
                        {account.personaName ?? account.username}
                      </Link>
                      <p
                        className={cn(
                          "truncate text-xs",
                          STATUS_TEXT[account.status],
                        )}
                      >
                        {STATUS_LABELS[account.status]}
                        {inGame && ` · ${account.gameName ?? `App ${account.appId}`}`}
                      </p>
                      <div className="mt-1.5 flex flex-wrap items-center gap-1.5">
                        {!inGame && (
                          <Pill icon={<Gamepad2 />}>
                            {account.gameName ?? `App ${account.appId}`}
                          </Pill>
                        )}
                        <Pill tone="primary" icon={<Clock />}>
                          <span className="font-semibold">
                            {formatHours(account.emulatedMinutes)}
                          </span>
                          &nbsp;on record
                        </Pill>
                        <PersonaPill state={account.personaState} />
                        {account.profile !== "Custom" ? (
                          <Pill tone="muted" icon={<Moon />}>
                            {account.profile}
                          </Pill>
                        ) : (
                          account.humanizeHours > 0 && (
                            <Pill tone="muted" icon={<Moon />}>
                              {account.humanizeHours} h/day
                            </Pill>
                          )
                        )}
                        {account.extraAppIds.length > 0 && (
                          <Pill tone="muted" icon={<Gamepad2 />}>
                            +{account.extraAppIds.length}
                          </Pill>
                        )}
                      </div>
                    </div>
                  </div>

                  {!readOnly && (
                    <div className="flex items-center gap-1.5">
                      {running ? (
                        <Button
                          size="sm"
                          variant="secondary"
                          aria-label={`Stop ${account.username}`}
                          onClick={() => void run(() => stopAccount(account.username))}
                        >
                          <Square /> Stop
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
                        trigger={
                          <Button
                            size="icon"
                            variant="ghost"
                            aria-label={`More actions for ${account.username}`}
                          >
                            <EllipsisVertical />
                          </Button>
                        }
                      >
                        {running &&
                          (account.manuallyPaused ? (
                            <MenuItem
                              onClick={() =>
                                void run(() => resumeAccount(account.username))
                              }
                            >
                              <Play /> Resume presence
                            </MenuItem>
                          ) : (
                            <MenuItem
                              title="Lets you launch the real game"
                              onClick={() =>
                                void run(() => pauseAccount(account.username))
                              }
                            >
                              <Pause /> Pause presence
                            </MenuItem>
                          ))}
                        <MenuItem onClick={() => onEdit?.(account)}>
                          <Pencil /> Edit account
                        </MenuItem>
                        <MenuSeparator />
                        <MenuItem destructive onClick={() => handleDelete(account)}>
                          <Trash2 /> Delete account
                        </MenuItem>
                      </Menu>
                    </div>
                  )}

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
