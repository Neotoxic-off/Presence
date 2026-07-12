import * as React from "react";
import { cva, type VariantProps } from "class-variance-authority";

import { cn } from "@/lib/utils";

const buttonVariants = cva(
  "inline-flex items-center justify-center gap-2 whitespace-nowrap rounded-md text-sm font-medium transition-[color,background-color,border-color,box-shadow] focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring disabled:pointer-events-none disabled:opacity-50 [&_svg]:size-4 [&_svg]:shrink-0",
  {
    variants: {
      variant: {
        default:
          "bg-gradient-to-b from-primary to-primary/75 text-primary-foreground shadow-[inset_0_1px_0_0_oklch(1_0_0/0.25)] hover:from-primary hover:to-primary hover:shadow-[inset_0_1px_0_0_oklch(1_0_0/0.3),0_0_18px_-6px_var(--primary)]",
        destructive:
          "border border-destructive/60 text-destructive hover:bg-destructive hover:text-destructive-foreground",
        outline:
          "border border-border bg-transparent text-muted-foreground hover:text-foreground hover:border-muted-foreground",
        secondary:
          "bg-gradient-to-b from-secondary to-secondary/70 text-secondary-foreground shadow-[inset_0_1px_0_0_oklch(1_0_0/0.06)] hover:from-secondary hover:to-secondary",
        ghost: "hover:bg-accent hover:text-accent-foreground",
      },
      size: {
        default: "h-9 px-4 py-2",
        sm: "h-8 rounded-md px-3 text-xs",
        icon: "h-8 w-8",
      },
    },
    defaultVariants: {
      variant: "default",
      size: "default",
    },
  },
);

export interface ButtonProps
  extends React.ButtonHTMLAttributes<HTMLButtonElement>,
    VariantProps<typeof buttonVariants> {}

const Button = React.forwardRef<HTMLButtonElement, ButtonProps>(
  ({ className, variant, size, ...props }, ref) => (
    <button
      className={cn(buttonVariants({ variant, size, className }))}
      ref={ref}
      {...props}
    />
  ),
);
Button.displayName = "Button";

export { Button, buttonVariants };
