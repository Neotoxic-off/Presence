"use client";

import { useId } from "react";

interface InfoTipProps {
  /** The help text, read as the button's description and shown on hover or focus. */
  readonly children: React.ReactNode;
  /** What the help is about, for the button's name, e.g. "About API tokens". */
  readonly label?: string;
}

/** A small "?" that shows a short help text on hover or keyboard focus. */
export function InfoTip({ children, label = "More info" }: InfoTipProps): React.JSX.Element {
  const tipId = useId();

  return (
    <span className="group relative inline-flex align-middle">
      <button
        type="button"
        aria-label={label}
        aria-describedby={tipId}
        className="grid size-5 place-items-center rounded-full border border-border text-[11px] font-semibold text-muted-foreground transition-colors hover:border-input hover:text-foreground"
      >
        ?
      </button>
      <span
        role="tooltip"
        id={tipId}
        className="pointer-events-none invisible absolute top-full left-1/2 z-20 mt-2 w-64 -translate-x-1/2 rounded-md border border-border bg-popover px-3 py-2 text-left text-xs leading-relaxed font-normal tracking-normal text-popover-foreground normal-case opacity-0 shadow-raised transition-opacity group-focus-within:visible group-focus-within:opacity-100 group-hover:visible group-hover:opacity-100"
      >
        {children}
      </span>
    </span>
  );
}
