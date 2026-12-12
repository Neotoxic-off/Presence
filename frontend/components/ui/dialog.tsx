"use client";

import { useEffect, useId, useRef } from "react";
import { X } from "lucide-react";

import { cn } from "@/lib/utils";
import { Button } from "@/components/ui/button";

interface DialogProps {
  title: string;
  description?: React.ReactNode;
  /** Escape, the Close button, or the parent unmounting the dialog. */
  onClose: () => void;
  children: React.ReactNode;
  className?: string;
}

/**
 * Native modal <dialog>, open while mounted: the browser traps the focus,
 * makes the page behind it inert and closes it on Escape.
 */
export function Dialog({
  title,
  description,
  onClose,
  children,
  className,
}: DialogProps): React.JSX.Element {
  const ref = useRef<HTMLDialogElement>(null);
  const titleId = useId();
  const descriptionId = useId();
  const opener = useRef<Element | null>(null);

  useEffect(() => {
    // Strict Mode runs the effect twice; an open dialog must not be reopened.
    if (ref.current && !ref.current.open) {
      opener.current = document.activeElement;
      ref.current.showModal();
    }
    return (): void => {
      // Unmounting skips the browser's own focus return: hand focus back to the
      // control that opened the dialog, unless that control went with it.
      if (opener.current instanceof HTMLElement && opener.current.isConnected) {
        opener.current.focus();
      }
    };
  }, []);

  return (
    <dialog
      ref={ref}
      aria-labelledby={titleId}
      aria-describedby={description ? descriptionId : undefined}
      onClose={onClose}
      className={cn(
        "open:animate-pop backdrop:animate-fade m-auto max-h-[calc(100dvh-2rem)] w-[min(28rem,calc(100vw-2rem))] overflow-y-auto rounded-tile border border-border bg-popover p-0 text-popover-foreground shadow-raised backdrop:bg-background/80 backdrop:backdrop-blur-sm",
        className,
      )}
    >
      <div className="flex items-start justify-between gap-3 border-b border-divider px-5 py-4">
        <div className="min-w-0">
          <h2 id={titleId} className="text-lg font-bold">
            {title}
          </h2>
          {description && (
            <p id={descriptionId} className="mt-1 text-[13px] text-muted-foreground">
              {description}
            </p>
          )}
        </div>
        <Button size="icon" variant="ghost" aria-label="Close" onClick={onClose}>
          <X />
        </Button>
      </div>
      {children}
    </dialog>
  );
}
