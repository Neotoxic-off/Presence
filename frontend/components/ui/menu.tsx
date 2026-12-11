"use client";

import * as React from "react";
import { useEffect, useRef, useState } from "react";
import { createPortal } from "react-dom";

import { cn } from "@/lib/utils";

/** Props the trigger button spreads, so it carries the toggle and its ARIA state. */
export interface MenuTriggerProps {
  onClick: (event: React.MouseEvent<HTMLElement>) => void;
  "aria-haspopup": "menu";
  "aria-expanded": boolean;
}

interface MenuProps {
  /** Renders the button that toggles the menu. */
  trigger: (props: MenuTriggerProps) => React.ReactNode;
  children: React.ReactNode;
  className?: string;
}

/**
 * Minimal dropdown styled after the Steam friends-list context menu:
 * flat dark panel, tight rows, accent highlight on hover.
 *
 * The panel is portaled to <body>: rows in the accounts list animate in
 * (rise-in), which gives every row its own stacking context, so an absolutely
 * positioned panel would be painted under the following rows no matter its
 * z-index.
 */
const CloseMenuContext = React.createContext<() => void>(() => undefined);

export function Menu({ trigger, children, className }: MenuProps): React.JSX.Element {
  const [open, setOpen] = useState(false);
  const [position, setPosition] = useState<{ top: number; right: number } | null>(null);
  const rootRef = useRef<HTMLDivElement>(null);
  const menuRef = useRef<HTMLDivElement>(null);

  function close(): void {
    setOpen(false);
  }

  function toggle(event: React.MouseEvent<HTMLElement>): void {
    if (open) {
      setOpen(false);
      return;
    }
    // Anchored to the trigger itself; read from the event, not a ref, outside render.
    const rect = event.currentTarget.getBoundingClientRect();
    setPosition({ top: rect.bottom + 4, right: window.innerWidth - rect.right });
    setOpen(true);
  }

  useEffect(() => {
    if (!open) return;

    function handlePointerDown(event: MouseEvent): void {
      const target = event.target;
      if (
        target instanceof Node &&
        !rootRef.current?.contains(target) &&
        !menuRef.current?.contains(target)
      ) {
        setOpen(false);
      }
    }

    function handleKeyDown(event: KeyboardEvent): void {
      if (event.key === "Escape") {
        setOpen(false);
      }
    }

    // The panel is fixed-positioned: close instead of drifting on scroll/resize.
    function handleClose(): void {
      setOpen(false);
    }

    document.addEventListener("mousedown", handlePointerDown);
    document.addEventListener("keydown", handleKeyDown);
    window.addEventListener("scroll", handleClose, true);
    window.addEventListener("resize", handleClose);
    return (): void => {
      document.removeEventListener("mousedown", handlePointerDown);
      document.removeEventListener("keydown", handleKeyDown);
      window.removeEventListener("scroll", handleClose, true);
      window.removeEventListener("resize", handleClose);
    };
  }, [open]);

  return (
    <div className="relative" ref={rootRef}>
      {trigger({ onClick: toggle, "aria-haspopup": "menu", "aria-expanded": open })}
      {open &&
        position &&
        createPortal(
          <div
            ref={menuRef}
            role="menu"
            style={{ top: position.top, right: position.right }}
            className={cn(
              "menu-in fixed z-50 min-w-44 rounded-md border border-border bg-popover py-1 shadow-[0_10px_28px_-8px_oklch(0_0_0/0.75)]",
              className,
            )}
          >
            <CloseMenuContext value={close}>{children}</CloseMenuContext>
          </div>,
          document.body,
        )}
    </div>
  );
}

interface MenuItemProps extends React.ButtonHTMLAttributes<HTMLButtonElement> {
  destructive?: boolean;
}

export function MenuItem({
  destructive,
  className,
  children,
  onClick,
  ...props
}: MenuItemProps): React.JSX.Element {
  const closeMenu = React.useContext(CloseMenuContext);
  return (
    <button
      type="button"
      role="menuitem"
      onClick={(event) => {
        onClick?.(event);
        closeMenu();
      }}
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

export function MenuSeparator(): React.JSX.Element {
  return <div className="my-1 h-px bg-border" role="separator" />;
}
