import * as React from "react";

import { cn } from "@/lib/utils";

/** Native checkbox drawn by `.checkbox` in globals.css instead of the OS blue box. */
function Checkbox({
  className,
  ...props
}: Omit<React.ComponentProps<"input">, "type">): React.JSX.Element {
  return <input type="checkbox" className={cn("checkbox size-4", className)} {...props} />;
}

export { Checkbox };
