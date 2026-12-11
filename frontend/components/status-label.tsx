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

/** Avatar dot: live pink, a hard error in full foreground, everything else quiet. */
export function statusDotClass(status: AccountStatus): string {
  if (status === "InGame") {
    return "bg-live-dot pulse-dot";
  }
  return status === "Error" ? "bg-foreground" : "bg-quiet";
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
