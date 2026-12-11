import * as React from "react";

import { cn } from "@/lib/utils";

const TONES = {
  neutral: "bg-secondary/80 text-foreground/90 border-border/60",
  primary: "bg-primary/12 text-primary border-primary/25",
  success: "bg-success/12 text-success border-success/25",
  warning: "bg-warning/12 text-warning border-warning/25",
  muted: "bg-muted/60 text-muted-foreground border-border/50",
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
        "inline-flex items-center gap-1.5 rounded-full border px-2.5 py-0.5 text-xs font-medium [&_svg]:size-3",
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
