"use client";

import { Pill } from "@/components/ui/pill";

type Tone = "neutral" | "muted";

/** Available states read in full; away-like ones step back. */
const STATES: Record<string, { label: string; tone: Tone }> = {
  Online: { label: "Online", tone: "neutral" },
  Away: { label: "Away", tone: "muted" },
  Snooze: { label: "Snooze", tone: "muted" },
  Busy: { label: "Busy", tone: "muted" },
  LookingToPlay: { label: "Looking to play", tone: "neutral" },
  LookingToTrade: { label: "Looking to trade", tone: "neutral" },
};

const DOT: Record<Tone, string> = {
  neutral: "bg-foreground",
  muted: "bg-quiet",
};

export function PersonaPill({
  state,
  className,
}: {
  state: string | null;
  className?: string;
}): React.JSX.Element | null {
  if (!state || state === "Offline" || state === "Invisible") {
    return null;
  }

  const meta = STATES[state] ?? { label: state, tone: "muted" as const };

  return (
    <Pill
      tone={meta.tone}
      icon={<span className={`size-1.5 rounded-full ${DOT[meta.tone]}`} />}
      className={className}
    >
      {meta.label}
    </Pill>
  );
}
