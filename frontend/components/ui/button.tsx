import * as React from "react";
import { cva, type VariantProps } from "class-variance-authority";

import { cn } from "@/lib/utils";

const buttonVariants = cva(
  "inline-flex items-center justify-center gap-2 whitespace-nowrap rounded-full text-sm font-semibold transition duration-fast ease-out-expo motion-safe:active:scale-[.97] active:duration-press disabled:pointer-events-none disabled:opacity-50 aria-disabled:pointer-events-none aria-disabled:opacity-50 [&_svg]:size-4 [&_svg]:shrink-0",
  {
    variants: {
      variant: {
        default: "bg-secondary text-foreground shadow-surface hover:bg-border",
        // White fill: the one main action of a screen.
        primary: "bg-primary text-primary-foreground hover:bg-primary-hover",
        destructive: "border border-destructive/40 text-destructive hover:bg-destructive/10",
        // Row-level delete, revoke or remove: an icon that turns red on hover. Needs an aria-label.
        remove: "text-muted-foreground hover:bg-destructive/10 hover:text-destructive",
        outline: "border border-border bg-card text-foreground hover:bg-secondary",
        secondary: "border border-border bg-card text-foreground hover:bg-secondary",
        ghost: "text-muted-foreground hover:bg-secondary hover:text-foreground",
      },
      size: {
        default: "h-9 px-4",
        sm: "h-8 px-3 text-[13px]",
        icon: "size-8",
      },
    },
    defaultVariants: {
      variant: "default",
      size: "default",
    },
  },
);

export interface ButtonProps
  extends React.ComponentProps<"button">, VariantProps<typeof buttonVariants> {
  /**
   * Blocks clicks and shows a spinner before the label while an action runs. The button
   * stays focusable (aria-disabled, not native disabled), so keyboard focus is not lost.
   */
  pending?: boolean | undefined;
}

function Button({
  className,
  variant,
  size,
  pending = false,
  disabled,
  onClick,
  children,
  ...props
}: ButtonProps): React.JSX.Element {
  return (
    <button
      className={cn(buttonVariants({ variant, size, className }))}
      disabled={disabled}
      aria-disabled={pending || undefined}
      aria-busy={pending || undefined}
      onClick={(event) => {
        if (pending) {
          // Also stops a submit button from submitting its form again.
          event.preventDefault();
          return;
        }
        onClick?.(event);
      }}
      {...props}
    >
      {pending && (
        <span
          aria-hidden
          className="size-3.5 shrink-0 animate-spin rounded-full border-2 border-current border-r-transparent"
        />
      )}
      {children}
    </button>
  );
}

export { Button, buttonVariants };
