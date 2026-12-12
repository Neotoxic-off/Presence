import {
  Circle,
  CircleX,
  LoaderCircle,
  MonitorPlay,
  Pause,
  Square,
  Users,
  type LucideIcon,
} from "lucide-react";

import type { AccountStatus } from "@/lib/api";
import { cn } from "@/lib/utils";

interface StatusStyle {
  label: string;
  icon: LucideIcon;
  className: string;
}

/**
 * Pink only for a live session; a problem reads from weight, icon and words.
 * Every state has its own icon and label, so none relies on color alone.
 */
const STATUS_STYLES: Record<AccountStatus, StatusStyle> = {
  InGame: {
    label: "In-game",
    icon: Circle,
    className: "font-medium text-live [&_svg]:size-2.5 [&_svg]:fill-current",
  },
  Connecting: {
    label: "Connecting",
    icon: LoaderCircle,
    className: "text-muted-foreground [&_svg]:motion-safe:animate-spin",
  },
  Authenticating: {
    label: "Authenticating",
    icon: LoaderCircle,
    className: "text-muted-foreground [&_svg]:motion-safe:animate-spin",
  },
  Paused: { label: "Paused (human break)", icon: Pause, className: "text-muted-foreground" },
  PlayingElsewhere: {
    label: "Playing elsewhere",
    icon: MonitorPlay,
    className: "font-medium text-foreground",
  },
  InUseElsewhere: { label: "In use", icon: Users, className: "font-medium text-foreground" },
  Error: { label: "Error", icon: CircleX, className: "font-semibold text-foreground" },
  Stopped: { label: "Stopped", icon: Square, className: "text-muted-foreground" },
};

/** Ring/dot colour and matching text colour of each state: pink live, lavender online, peach paused. */
const STATUS_TONES: Record<AccountStatus, { fill: string; text: string }> = {
  InGame: { fill: "bg-live", text: "text-live" },
  Connecting: { fill: "bg-lavender", text: "text-lavender" },
  Authenticating: { fill: "bg-lavender", text: "text-lavender" },
  PlayingElsewhere: { fill: "bg-lavender", text: "text-lavender" },
  InUseElsewhere: { fill: "bg-lavender", text: "text-lavender" },
  Paused: { fill: "bg-peach", text: "text-peach" },
  // A hard error stands out in full white, never in a pink that reads as live.
  Error: { fill: "bg-foreground", text: "font-semibold text-foreground" },
  Stopped: { fill: "bg-quiet", text: "text-muted-foreground" },
};

/** Fill class of the round ring around an account avatar. */
export function statusRingClass(status: AccountStatus): string {
  return STATUS_TONES[status].fill;
}

/** The state's label in its tone, e.g. under an avatar. */
export function StatusCaption({ status }: { status: AccountStatus }): React.JSX.Element {
  return <span className={STATUS_TONES[status].text}>{STATUS_STYLES[status].label}</span>;
}

interface StatusLabelProps {
  status: AccountStatus;
  title?: string | undefined;
  className?: string;
}

export function StatusLabel({ status, title, className }: StatusLabelProps): React.JSX.Element {
  const { label, icon: Icon, className: tone } = STATUS_STYLES[status];

  return (
    <span
      title={title}
      className={cn(
        "inline-flex items-center gap-1.5 text-[13px] whitespace-nowrap [&_svg]:size-3.5 [&_svg]:shrink-0",
        tone,
        className,
      )}
    >
      <Icon aria-hidden />
      {label}
    </span>
  );
}
