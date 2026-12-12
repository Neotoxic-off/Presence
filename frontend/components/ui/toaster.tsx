"use client";

import { useSyncExternalStore } from "react";
import { X } from "lucide-react";

import { toastStore } from "@/lib/toast";
import { cn } from "@/lib/utils";
import { Button } from "@/components/ui/button";

/** Bottom-right stack of the toasts `toast()` shows, announced politely. */
export function Toaster(): React.JSX.Element {
  const toasts = useSyncExternalStore(
    toastStore.subscribe,
    toastStore.getSnapshot,
    toastStore.getSnapshot,
  );

  return (
    <div
      role="status"
      aria-live="polite"
      className="pointer-events-none fixed right-4 bottom-[calc(1rem+var(--toast-lift,0rem))] z-50 flex w-[min(24rem,calc(100vw-2rem))] flex-col gap-2"
    >
      {toasts.map(({ id, message, action, leaving }) => (
        <div
          key={id}
          // A leaving toast is fading out: inert, so its Undo cannot run a second time.
          inert={leaving}
          // The toast waits while it is pointed at or focused, so it can be read and acted on.
          onPointerEnter={() => {
            toastStore.pause(id);
          }}
          onPointerLeave={(event) => {
            if (!event.currentTarget.contains(document.activeElement)) toastStore.resume(id);
          }}
          onFocus={() => {
            toastStore.pause(id);
          }}
          onBlur={(event) => {
            const toastElement = event.currentTarget;
            if (!toastElement.contains(event.relatedTarget) && !toastElement.matches(":hover")) {
              toastStore.resume(id);
            }
          }}
          className={cn(
            "pointer-events-auto flex items-center gap-3 rounded-lg border border-border bg-popover py-2 pr-2 pl-4 text-sm text-popover-foreground shadow-raised",
            leaving ? "animate-fade-out" : "animate-rise",
          )}
        >
          <p className="min-w-0 flex-1">{message}</p>
          {action && (
            <Button
              size="sm"
              onClick={() => {
                action.run();
                toastStore.dismiss(id);
              }}
            >
              {action.label}
            </Button>
          )}
          <Button
            size="icon"
            variant="ghost"
            aria-label="Dismiss"
            onClick={() => {
              toastStore.dismiss(id);
            }}
          >
            <X />
          </Button>
        </div>
      ))}
    </div>
  );
}
