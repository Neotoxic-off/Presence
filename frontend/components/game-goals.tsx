"use client";

import { useState } from "react";

import { updateAccount, type Account } from "@/lib/api";
import { goalEta, refundNote } from "@/lib/account-tools";
import { formatHours } from "@/lib/format";
import { toast } from "@/lib/toast";
import { cn } from "@/lib/utils";
import { GameCapsule } from "@/components/game-capsule";
import { Pill } from "@/components/ui/pill";
import { InfoTip } from "@/components/ui/info-tip";
import { useScheduleWeek } from "@/components/schedule-week";
import { Button } from "@/components/ui/button";
import { Card, CardContent } from "@/components/ui/card";
import { Input } from "@/components/ui/input";

interface GameGoalsProps {
  account: Account;
  onError: (message: string) => void;
}

/**
 * Per-game hour goals. Every announced game collects Steam playtime at the
 * same time, so each one gets its own target: a game that reaches it stops
 * being announced, and the account stops once they all have.
 */
export function GameGoals({ account, onError }: GameGoalsProps): React.JSX.Element | null {
  const announced = [account.appId, ...account.extraAppIds].filter((id) => id > 0);

  const [goals, setGoals] = useState<Record<string, string>>(() =>
    Object.fromEntries(
      announced.map((appId) => [
        String(appId),
        account.goalHoursByApp[String(appId)] ? String(account.goalHoursByApp[String(appId)]) : "",
      ]),
    ),
  );
  const [saving, setSaving] = useState(false);
  const hoursPerDay = useScheduleWeek(account.username).map((day) => day.hours[account.profile]);

  const dirty = announced.some((appId) => {
    const stored = account.goalHoursByApp[String(appId)] ?? 0;
    return (Number(goals[String(appId)]) || 0) !== stored;
  });

  function minutesOf(appId: number): number {
    return account.emulatedByGame.find((game) => game.appId === appId)?.minutes ?? 0;
  }

  function nameOf(appId: number): string {
    if (appId === account.appId && account.gameName) {
      return account.gameName;
    }
    return account.emulatedByGame.find((game) => game.appId === appId)?.name ?? `App ${appId}`;
  }

  async function save(): Promise<void> {
    setSaving(true);
    try {
      await updateAccount(account.username, {
        goalHoursByApp: Object.fromEntries(
          announced
            .map((appId) => [String(appId), Number(goals[String(appId)]) || 0] as const)
            .filter(([, hours]) => hours > 0),
        ),
      });
      toast("Saved the hour goals.");
    } catch (err) {
      onError(err instanceof Error ? err.message : "Request failed");
    } finally {
      setSaving(false);
    }
  }

  if (announced.length === 0) {
    return null;
  }

  return (
    <Card>
      <CardContent className="space-y-4 p-4 sm:p-5">
        <div className="flex flex-wrap items-center justify-between gap-3">
          <div>
            <p className="text-[17px] font-semibold">Hour goals</p>
            <p className="mt-1 text-[13px] text-muted-foreground">
              A game that reaches its goal stops being announced. Empty = farm forever.
            </p>
          </div>
          <Button size="sm" onClick={() => void save()} disabled={!dirty} pending={saving}>
            Save goals
          </Button>
        </div>

        <div className="space-y-3">
          {announced.map((appId) => {
            const goal = Number(goals[String(appId)]) || 0;
            const minutes = minutesOf(appId);
            const percent = goal > 0 ? Math.min(100, (minutes / (goal * 60)) * 100) : 0;
            const done = goal > 0 && percent >= 100;
            const eta = goal > 0 && !done ? goalEta(goal * 60 - minutes, hoursPerDay) : null;
            const refund = refundNote(account.refundableUntil[String(appId)], new Date());

            return (
              <div key={appId} className="flex flex-wrap items-center gap-x-3 gap-y-2">
                <GameCapsule appId={appId} className="h-[45px] w-[120px]" />
                <div className="order-3 min-w-0 basis-full xs:order-none xs:basis-auto xs:flex-1">
                  <div className="flex items-baseline justify-between gap-3">
                    <p className="truncate text-sm">
                      {nameOf(appId)}
                      {appId === account.appId && (
                        <span className="ml-1.5 text-[13px] text-muted-foreground">main</span>
                      )}
                      {refund && (
                        <>
                          <Pill tone="warning" className="ml-1.5">
                            Refundable
                          </Pill>
                          <InfoTip label="About the refund">{refund}</InfoTip>
                        </>
                      )}
                    </p>
                    <p className="shrink-0 text-[13px] text-muted-foreground tabular-nums">
                      <span key={minutes} className="inline-block animate-tick">
                        {formatHours(minutes)}
                      </span>
                      {goal > 0 && ` / ${goal} h`}
                      {eta && ` · ${eta}`}
                    </p>
                  </div>
                  <div className="mt-1 h-1 rounded-sm bg-secondary">
                    <div
                      className={cn(
                        "h-1 animate-fill rounded-sm",
                        done ? "bg-foreground" : "bg-meter",
                      )}
                      style={{ width: `${goal > 0 ? Math.max(2, percent) : 0}%` }}
                    />
                  </div>
                </div>
                <div className="ml-auto flex shrink-0 items-center gap-1.5">
                  <Input
                    type="number"
                    min={0}
                    step={1}
                    aria-label={`Goal in hours for ${nameOf(appId)}`}
                    placeholder="—"
                    value={goals[String(appId)] ?? ""}
                    onChange={(event) => {
                      setGoals((current) => ({
                        ...current,
                        [String(appId)]: event.target.value,
                      }));
                    }}
                    className="h-8 w-20"
                  />
                  <span className="text-[13px] text-muted-foreground">h</span>
                </div>
              </div>
            );
          })}
        </div>
      </CardContent>
    </Card>
  );
}
