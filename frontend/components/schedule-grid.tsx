"use client";

import { useState } from "react";

import { updateAccount } from "@/lib/api";
import { cn } from "@/lib/utils";
import { Button } from "@/components/ui/button";
import { Card, CardContent } from "@/components/ui/card";

const DAY_LABELS = ["Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun"];
// Row order Monday-first; storage uses .NET day order (Sunday = 0).
const DOTNET_DAYS = [1, 2, 3, 4, 5, 6, 0];

function offsetHours(): number {
  return Math.round(-new Date().getTimezoneOffset() / 60);
}

// Storage is UTC-indexed; the grid works in local hours.
function fromUtc(schedule: string | null): boolean[] {
  const offset = offsetHours();
  const local = new Array<boolean>(168).fill(true);

  if (!schedule || schedule.length !== 168) {
    return local;
  }
  for (let index = 0; index < 168; index++) {
    local[index] = schedule[(index - offset + 336) % 168] === "1";
  }
  return local;
}

function toUtc(local: boolean[]): string {
  const offset = offsetHours();
  const utc: string[] = new Array(168);

  for (let index = 0; index < 168; index++) {
    utc[index] = local[(index + offset + 336) % 168] ? "1" : "0";
  }
  return utc.join("");
}

interface ScheduleGridProps {
  username: string;
  initial: string | null;
  onError: (message: string) => void;
}

export function ScheduleGrid({ username, initial, onError }: ScheduleGridProps) {
  const [cells, setCells] = useState<boolean[]>(() => fromUtc(initial));
  const [dirty, setDirty] = useState(false);
  const [saving, setSaving] = useState(false);

  function toggle(index: number) {
    setCells((current) => {
      const next = [...current];
      next[index] = !next[index];
      return next;
    });
    setDirty(true);
  }

  function toggleDay(dotnetDay: number) {
    setCells((current) => {
      const next = [...current];
      const start = dotnetDay * 24;
      const allOn = next.slice(start, start + 24).every(Boolean);
      for (let hour = 0; hour < 24; hour++) {
        next[start + hour] = !allOn;
      }
      return next;
    });
    setDirty(true);
  }

  async function save() {
    setSaving(true);
    try {
      await updateAccount(username, { weeklySchedule: toUtc(cells) });
      setDirty(false);
    } catch (err) {
      onError(err instanceof Error ? err.message : "Request failed");
    } finally {
      setSaving(false);
    }
  }

  return (
    <Card className="rise-in">
      <CardContent className="space-y-3 p-5">
        <div className="flex items-center justify-between">
          <p className="text-[11px] font-medium uppercase tracking-[0.2em] text-muted-foreground">
            Weekly schedule — local time
          </p>
          <Button size="sm" onClick={() => void save()} disabled={!dirty || saving}>
            {saving ? "Saving…" : "Save schedule"}
          </Button>
        </div>

        <div className="space-y-1">
          <div className="ml-11 flex text-[9px] text-muted-foreground">
            {Array.from({ length: 24 }, (_, hour) => (
              <span key={hour} className="flex-1 text-center">
                {hour % 6 === 0 ? hour : ""}
              </span>
            ))}
          </div>

          {DOTNET_DAYS.map((dotnetDay, row) => (
            <div key={dotnetDay} className="flex items-center gap-1.5">
              <button
                type="button"
                onClick={() => toggleDay(dotnetDay)}
                className="w-9 shrink-0 text-left text-[10px] uppercase tracking-wider text-muted-foreground transition-colors hover:text-foreground"
                title="Toggle whole day"
              >
                {DAY_LABELS[row]}
              </button>
              <div className="flex flex-1 gap-[3px]">
                {Array.from({ length: 24 }, (_, hour) => {
                  const index = dotnetDay * 24 + hour;
                  return (
                    <button
                      key={hour}
                      type="button"
                      aria-label={`${DAY_LABELS[row]} ${hour}:00 ${cells[index] ? "emulating" : "paused"}`}
                      onClick={() => toggle(index)}
                      className={cn(
                        "h-4 flex-1 rounded-[2px] transition-colors",
                        cells[index]
                          ? "bg-primary/70 hover:bg-primary"
                          : "bg-secondary hover:bg-secondary/60",
                      )}
                    />
                  );
                })}
              </div>
            </div>
          ))}
        </div>

        <p className="text-xs text-muted-foreground">
          <span className="mr-1.5 inline-block size-2.5 rounded-[2px] bg-primary/70 align-middle" />
          Emulating
          <span className="mx-1.5 ml-4 inline-block size-2.5 rounded-[2px] bg-secondary align-middle" />
          Paused
        </p>
      </CardContent>
    </Card>
  );
}
