"use client";

import * as React from "react";

import { cn } from "@/lib/utils";

export interface TabItem<T extends string> {
  value: T;
  label: string;
  /** Short counter shown next to the label, e.g. "12 / 45". */
  hint?: string | undefined;
}

interface TabsProps<T extends string> {
  items: readonly TabItem<T>[];
  value: T;
  onChange: (value: T) => void;
  className?: string;
}

/**
 * Underlined tab strip — one row of the page's sections instead of stacking
 * every card at once. Arrow keys move between tabs, as a tablist should.
 */
export function Tabs<T extends string>({
  items,
  value,
  onChange,
  className,
}: TabsProps<T>): React.JSX.Element {
  function move(index: number, step: number): void {
    const target = items[(index + step + items.length) % items.length];
    if (target) {
      onChange(target.value);
    }
  }

  return (
    <div
      role="tablist"
      aria-label="Account sections"
      className={cn(
        // Edge-to-edge scroller on a phone so a long strip never widens the page.
        "scroll-x -mx-4 flex items-center gap-1 border-b border-border/70 px-4 sm:mx-0 sm:px-0",
        className,
      )}
    >
      {items.map((item, index) => {
        const active = item.value === value;
        return (
          <button
            key={item.value}
            role="tab"
            type="button"
            aria-selected={active}
            tabIndex={active ? 0 : -1}
            onClick={() => {
              onChange(item.value);
            }}
            onKeyDown={(event) => {
              if (event.key === "ArrowRight") {
                event.preventDefault();
                move(index, 1);
              } else if (event.key === "ArrowLeft") {
                event.preventDefault();
                move(index, -1);
              }
            }}
            className={cn(
              "-mb-px shrink-0 border-b-2 px-3 py-2 text-[11px] font-medium uppercase tracking-[0.2em] transition-colors",
              active
                ? "border-primary text-foreground"
                : "border-transparent text-muted-foreground hover:text-foreground",
            )}
          >
            {item.label}
            {item.hint && (
              <span className="ml-1.5 tracking-normal text-muted-foreground tabular-nums">
                {item.hint}
              </span>
            )}
          </button>
        );
      })}
    </div>
  );
}
