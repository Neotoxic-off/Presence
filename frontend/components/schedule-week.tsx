"use client";

import type { BehaviorProfile } from "@/lib/api";
import { getSchedulePreview, weekdayOf, type ScheduleDay } from "@/lib/account-tools";
import { useInsight } from "@/components/steam-insight-card";

/** The account's next 7 local days under every profile; empty while loading or failed. */
export function useScheduleWeek(username: string): ScheduleDay[] {
  const { insight } = useInsight(username, getSchedulePreview);
  return insight.state === "ready" ? insight.value : [];
}

interface ScheduleWeekProps {
  days: readonly ScheduleDay[];
  profile: BehaviorProfile;
}

/** "Mon 4.5 h · Tue 5 h …": in-game hours per day under the chosen profile. */
export function ScheduleWeek({ days, profile }: ScheduleWeekProps): React.JSX.Element | null {
  if (days.length === 0) return null;

  return (
    <ul
      aria-label="In-game hours, next 7 days"
      className="flex w-full flex-wrap gap-x-3 gap-y-0.5 text-[12px] text-muted-foreground tabular-nums"
    >
      {days.map((day) => (
        <li key={day.date}>
          {weekdayOf(day.date)} {day.hours[profile]} h
        </li>
      ))}
    </ul>
  );
}
