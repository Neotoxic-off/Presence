"use client";

import { Pill } from "@/components/ui/pill";

type Tone = "success" | "warning" | "muted";

const STATES: Record<string, { label: string; tone: Tone }> = {
  Online: { label: "Online", tone: "success" },
  Away: { label: "Away", tone: "warning" },
  Snooze: { label: "Snooze", tone: "warning" },
  Busy: { label: "Busy", tone: "warning" },
  LookingToPlay: { label: "Looking to play", tone: "success" },
  LookingToTrade: { label: "Looking to trade", tone: "success" },
};

const DOT: Record<Tone, string> = {
  success: "bg-success",
  warning: "bg-warning",
  muted: "bg-muted-foreground/60",
};

export function PersonaPill({ state }: { state: string | null }): React.JSX.Element | null {
  if (!state || state === "Offline" || state === "Invisible") {
    return null;
  }

  const meta = STATES[state] ?? { label: state, tone: "muted" as const };

  return (
    <Pill tone={meta.tone} icon={<span className={`size-1.5 rounded-full ${DOT[meta.tone]}`} />}>
      {meta.label}
    </Pill>
  );
}
