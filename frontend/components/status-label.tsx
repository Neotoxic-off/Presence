import type { AccountStatus } from "@/lib/api";
import { statusText } from "@/lib/account-row";
import { cn } from "@/lib/utils";
import { MOTION_BASE_MS, useEntrance } from "@/lib/use-entrance";

interface StatusStyle {
  /** Dot colour; in-game uses the breathing live dot instead. */
  dot: string;
  text: string;
}

/**
 * Pink only for a live session, and only as its dot; red for a failure. The
 * words carry the state in the foreground colour, so none relies on colour alone.
 */
const STATUS_STYLES: Record<AccountStatus, StatusStyle> = {
  InGame: { dot: "live-dot", text: "font-medium" },
  Connecting: { dot: "bg-muted-foreground", text: "" },
  Authenticating: { dot: "bg-muted-foreground", text: "" },
  Paused: { dot: "bg-warning", text: "" },
  PlayingElsewhere: { dot: "bg-muted-foreground", text: "font-medium" },
  InUseElsewhere: { dot: "bg-muted-foreground", text: "font-medium" },
  Error: { dot: "bg-destructive", text: "font-semibold" },
  Stopped: { dot: "bg-quiet", text: "text-muted-foreground" },
};

/** Fill of the round ring around an account avatar: pink while in-game, neutral otherwise. */
export function statusRingClass(status: AccountStatus): string {
  return cn(
    "transition-colors duration-base ease-out-expo",
    status === "InGame" ? "bg-live" : "bg-quiet",
  );
}

/** The state's bare label, e.g. under an avatar; keyed so a real change fades it in. */
export function StatusCaption({ status }: { status: AccountStatus }): React.JSX.Element {
  return (
    <span key={status} className={cn("animate-fade", STATUS_STYLES[status].text)}>
      {statusText(status)}
    </span>
  );
}

interface StatusLabelProps {
  status: AccountStatus;
  /** Words shown after the dot; the state's own label by default. */
  label?: string;
  title?: string | undefined;
  className?: string;
}

export function StatusLabel({
  status,
  label = statusText(status),
  title,
  className,
}: StatusLabelProps): React.JSX.Element {
  const { dot, text } = STATUS_STYLES[status];
  // Only after mount or a real change: a row the sort moves must not fade again.
  const fading = useEntrance(MOTION_BASE_MS, status);

  return (
    // Keyed on the state: a real change remounts the label and fades it in; a plain re-render does not.
    <span
      key={status}
      title={title}
      className={cn(
        "inline-flex min-w-0 items-center gap-2 text-[13px] whitespace-nowrap text-foreground",
        fading && "animate-fade",
        text,
        className,
      )}
    >
      <span aria-hidden className={cn("size-2 shrink-0 rounded-full", dot)} />
      <span className="truncate">{label}</span>
    </span>
  );
}
