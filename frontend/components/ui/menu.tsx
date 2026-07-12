"use client";

import * as React from "react";
import { useEffect, useRef, useState } from "react";

import { cn } from "@/lib/utils";

interface MenuProps {
  /** Element that toggles the menu; wrapped so any node works. */
  trigger: React.ReactNode;
  children: React.ReactNode;
  className?: string;
}

/**
 * Minimal dropdown styled after the Steam friends-list context menu:
 * flat dark panel, tight rows, accent highlight on hover.
 */
export function Menu({ trigger, children, className }: MenuProps) {
  const [open, setOpen] = useState(false);
  const rootRef = useRef<HTMLDivElement>(null);

  useEffect(() => {
    if (!open) return;

    function handlePointerDown(event: MouseEvent) {
      if (!rootRef.current?.contains(event.target as Node)) {
        setOpen(false);
      }
    }

    function handleKeyDown(event: KeyboardEvent) {
      if (event.key === "Escape") {
        setOpen(false);
      }
    }

    document.addEventListener("mousedown", handlePointerDown);
    document.addEventListener("keydown", handleKeyDown);
    return () => {
      document.removeEventListener("mousedown", handlePointerDown);
      document.removeEventListener("keydown", handleKeyDown);
    };
  }, [open]);

  return (
    <div className="relative" ref={rootRef}>
      <div
        role="button"
        aria-haspopup="menu"
        aria-expanded={open}
        onClick={() => setOpen((value) => !value)}
      >
        {trigger}
      </div>
      {open && (
        <div
          role="menu"
          className={cn(
            "menu-in absolute right-0 top-full z-30 mt-1 min-w-44 rounded-md border border-border bg-popover py-1 shadow-[0_10px_28px_-8px_oklch(0_0_0/0.75)]",
            className,
          )}
          onClick={() => setOpen(false)}
        >
          {children}
        </div>
      )}
    </div>
  );
}

interface MenuItemProps extends React.ButtonHTMLAttributes<HTMLButtonElement> {
  destructive?: boolean;
}

export function MenuItem({ destructive, className, children, ...props }: MenuItemProps) {
  return (
    <button
      type="button"
      role="menuitem"
      className={cn(
        "flex w-full items-center gap-2.5 px-3 py-1.5 text-left text-sm transition-colors [&_svg]:size-3.5 [&_svg]:shrink-0",
        destructive
          ? "text-destructive hover:bg-destructive/10"
          : "text-foreground/90 hover:bg-accent hover:text-foreground",
        className,
      )}
      {...props}
    >
      {children}
    </button>
  );
}

export function MenuSeparator() {
  return <div className="my-1 h-px bg-border" role="separator" />;
}
