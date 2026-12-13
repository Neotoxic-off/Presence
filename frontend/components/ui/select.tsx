import * as React from "react";

import { cn } from "@/lib/utils";

/** Native select in the Input look; `.select` in globals.css swaps the OS arrow for a themed chevron. */
function Select({ className, ...props }: React.ComponentProps<"select">): React.JSX.Element {
  return (
    <select
      className={cn(
        "select flex h-9 rounded-md border border-input bg-background pr-8 pl-3 text-sm text-foreground transition-colors hover:border-meter disabled:cursor-not-allowed disabled:opacity-50",
        className,
      )}
      {...props}
    />
  );
}

export { Select };
