import * as React from "react";

import { cn } from "@/lib/utils";

/** Severity reads from weight, icon and words; the status hue only backs them up. */
const TONES = {
  neutral: "text-foreground",
  success: "text-success",
  warning: "font-semibold text-warning",
  destructive: "font-semibold text-destructive",
  muted: "text-muted-foreground",
} as const;

interface PillProps extends React.HTMLAttributes<HTMLSpanElement> {
  tone?: keyof typeof TONES;
  icon?: React.ReactNode;
}

export function Pill({
  tone = "neutral",
  icon,
  className,
  children,
  ...props
}: PillProps): React.JSX.Element {
  return (
    <span
      className={cn(
        "inline-flex items-center gap-1.5 text-[13px] whitespace-nowrap [&_svg]:size-3.5 [&_svg]:shrink-0",
        TONES[tone],
        className,
      )}
      {...props}
    >
      {icon}
      {children}
    </span>
  );
}
