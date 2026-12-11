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
import { isDemoAccount } from "@/lib/demo";
import { formatHours } from "@/lib/format";
import { GameCapsule } from "@/components/game-capsule";
import { PlayerAvatar } from "@/components/player-avatar";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Card, CardContent, CardHeader, CardTitle } from "@/components/ui/card";
import { Menu, MenuItem, MenuSeparator } from "@/components/ui/menu";
import { Pill } from "@/components/ui/pill";
import { PersonaPill } from "@/components/persona-pill";
import { TokenPill } from "@/components/token-pill";

const STATUS_VARIANTS: Record<
  AccountStatus,
  "default" | "success" | "warning" | "destructive" | "muted"
> = {
  InGame: "success",
  Connecting: "warning",
  Authenticating: "warning",
  Paused: "muted",
  PlayingElsewhere: "default",
  InUseElsewhere: "default",
  Error: "destructive",
  Stopped: "muted",
};

const STATUS_LABELS: Record<AccountStatus, string> = {
  InGame: "In-Game",
  Connecting: "Connecting",
  Authenticating: "Authenticating",
  Paused: "Paused (human break)",
  PlayingElsewhere: "Playing elsewhere",
  InUseElsewhere: "In use",
  Error: "Error",
  Stopped: "Stopped",
};

const STATUS_DOTS: Record<AccountStatus, string> = {
  InGame: "bg-success pulse-dot",
  Connecting: "bg-warning",
  Authenticating: "bg-warning",
  Paused: "bg-muted-foreground/60",
  PlayingElsewhere: "bg-primary",
  InUseElsewhere: "bg-primary",
  Error: "bg-destructive",
  Stopped: "bg-muted-foreground/40",
};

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

interface AccountsTableProps {
  accounts: Account[] | null;
  onEdit?: (account: Account) => void;
  onConfigureGames?: (account: Account) => void;
  onError: (message: string) => void;
  // Dashboard view: hide start/stop/edit/delete, keep it monitoring-only.
  readOnly?: boolean;
  emptyHint?: string;
}

export function AccountsTable({
  accounts,
  onEdit,
  onConfigureGames,
  onError,
  readOnly = false,
  emptyHint = "No accounts yet. Add one below to get started.",
}: AccountsTableProps): React.JSX.Element {
  // The SSE stream picks up the state change; nothing to refresh here.
  async function run(action: () => Promise<void>): Promise<void> {
    try {
      await action();
    } catch (err) {
      onError(err instanceof Error ? err.message : "Request failed");
    }
  }

  function handleDelete(account: Account): void {
    if (window.confirm(`Delete '${account.username}'? Its stored token is removed too.`)) {
      void run(() => deleteAccount(account.username));
    }
  }

  return (
    <Card className="rise-in">
      <CardHeader className="flex-row items-center justify-between space-y-0 p-4 pb-4 sm:p-6 sm:pb-4">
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
              <li key={index} className="flex animate-pulse items-center gap-5 px-4 py-4 sm:px-6">
                <div className="h-11 w-[116px] rounded-sm bg-secondary/60" />
                <div className="space-y-2">
                  <div className="h-3 w-32 rounded bg-secondary/60" />
                  <div className="h-2.5 w-44 rounded bg-secondary/40" />
                </div>
              </li>
            ))}
          </ul>
        ) : accounts.length === 0 ? (
          <div className="flex flex-col items-center gap-2 px-4 pb-10 pt-6 text-center sm:px-6">
            <span className="size-2 rounded-full bg-muted-foreground/40" aria-hidden />
            <p className="text-sm text-muted-foreground">{emptyHint}</p>
          </div>
        ) : (
          <ul className="divide-y divide-border/70 border-t border-border/70">
            {[...accounts]
              .sort(
                (a, b) =>
                  STATUS_ORDER[a.status] - STATUS_ORDER[b.status] ||
                  (a.personaName ?? a.username).localeCompare(b.personaName ?? b.username),
              )
              .map((account) => {
                const inGame = account.status === "InGame";
                const running = account.status !== "Stopped" && account.status !== "Error";

                return (
                  <li
                    key={account.username}
                    className={cn(
                      "rise-in relative flex flex-wrap items-center gap-x-5 gap-y-3 px-4 py-4 transition-colors hover:bg-secondary/30 sm:px-6",
                      inGame && "bg-success/[0.05]",
                    )}
                  >
                    {inGame && (
                      <span className="absolute inset-y-0 left-0 w-0.5 bg-success" aria-hidden />
                    )}

                    <GameCapsule
                      key={account.appId}
                      appId={account.appId}
                      className="order-1 h-10 w-[104px] shrink-0 sm:order-none sm:h-11 sm:w-[116px]"
                    />

                    {/* Identity and pills take the whole width on a phone, then
                      sit beside the capsule once there is room. */}
                    <div className="order-3 flex min-w-0 flex-1 basis-full items-center gap-3 sm:order-none sm:basis-0">
                      <div className="relative shrink-0">
                        <PlayerAvatar
                          username={account.username}
                          name={account.personaName}
                          className="size-9"
                        />
                        <span
                          className={cn(
                            "absolute -bottom-0.5 -right-0.5 size-3 rounded-full ring-2 ring-card",
                            STATUS_DOTS[account.status],
                          )}
                          aria-hidden
                        />
                      </div>
                      <div className="min-w-0 flex-1">
                        <Link
                          href={`/accounts/${encodeURIComponent(account.username)}`}
                          className="block truncate text-sm font-bold hover:text-primary hover:underline"
                        >
                          {account.personaName ?? account.username}
                        </Link>
                        <div className="mt-1 flex flex-wrap items-center gap-1.5">
                          <Pill icon={<Gamepad2 />}>
                            {account.appId === 0
                              ? "No game yet"
                              : (account.gameName ?? `App ${account.appId}`)}
                            {account.extraAppIds.length > 0 && ` +${account.extraAppIds.length}`}
                          </Pill>
                          <Pill tone="primary" icon={<Clock />}>
                            <span className="font-semibold">
                              {formatHours(account.emulatedMinutes)}
                            </span>
                          </Pill>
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
                          <PersonaPill state={account.personaState} />
                          <TokenPill account={account} />
                          {isDemoAccount(account.username) && (
                            <Pill tone="warning" title="Local demo data — not a real Steam account">
                              Demo
                            </Pill>
                          )}
                        </div>
                      </div>
                    </div>

                    <Badge
                      variant={STATUS_VARIANTS[account.status]}
                      className="order-2 ml-auto shrink-0 sm:order-none sm:ml-0"
                    >
                      {STATUS_LABELS[account.status]}
                    </Badge>

                    {!readOnly && (
                      <div className="order-4 ml-auto flex shrink-0 items-center gap-1.5 sm:order-none">
                        {running ? (
                          <Button
                            size="sm"
                            variant="secondary"
                            aria-label={`Stop ${account.username}`}
                            onClick={() => void run(() => stopAccount(account.username))}
                          >
                            <Square /> Stop
                          </Button>
                        ) : account.appId === 0 && onConfigureGames ? (
                          <Button
                            size="sm"
                            aria-label={`Pick games for ${account.username}`}
                            onClick={() => {
                              onConfigureGames(account);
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
                          {running &&
                            (account.manuallyPaused ? (
                              <MenuItem
                                onClick={() => void run(() => resumeAccount(account.username))}
                              >
                                <Play /> Resume presence
                              </MenuItem>
                            ) : (
                              <MenuItem
                                title="Lets you launch the real game"
                                onClick={() => void run(() => pauseAccount(account.username))}
                              >
                                <Pause /> Pause presence
                              </MenuItem>
                            ))}
                          {onConfigureGames && (
                            <MenuItem
                              onClick={() => {
                                onConfigureGames(account);
                              }}
                            >
                              <Gamepad2 /> Games…
                            </MenuItem>
                          )}
                          <MenuItem onClick={() => onEdit?.(account)}>
                            <Pencil /> Edit account
                          </MenuItem>
                          <MenuSeparator />
                          <MenuItem
                            destructive
                            onClick={() => {
                              handleDelete(account);
                            }}
                          >
                            <Trash2 /> Delete account
                          </MenuItem>
                        </Menu>
                      </div>
                    )}

                    {account.lastError && (
                      <p className="order-5 w-full break-words text-xs text-destructive sm:order-none sm:pl-5">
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
