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
  /** Prefix of the tab and panel ids, which tie each tab to its panel. */
  idPrefix: string;
  items: readonly TabItem<T>[];
  value: T;
  onChange: (value: T) => void;
  className?: string;
}

interface TabPanelProps {
  role: "tabpanel";
  id: string;
  "aria-labelledby": string;
}

/** Props for the panel the tab `value` of the strip `idPrefix` shows. */
export function tabPanelProps(idPrefix: string, value: string): TabPanelProps {
  return {
    role: "tabpanel",
    id: `${idPrefix}-panel-${value}`,
    "aria-labelledby": `${idPrefix}-tab-${value}`,
  };
}

/**
 * Underlined tab strip — one row of the page's sections instead of stacking
 * every card at once. Arrow keys move between tabs, as a tablist should.
 */
export function Tabs<T extends string>({
  idPrefix,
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
        "scroll-x -mx-4 flex items-center gap-1.5 px-4 py-1 sm:mx-0 sm:px-0",
        className,
      )}
    >
      {items.map((item, index) => {
        const active = item.value === value;
        return (
          <button
            key={item.value}
            id={`${idPrefix}-tab-${item.value}`}
            role="tab"
            type="button"
            aria-selected={active}
            aria-controls={`${idPrefix}-panel-${item.value}`}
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
              "shrink-0 rounded-full px-4 py-2 text-sm transition-colors",
              active
                ? "bg-foreground font-bold text-background"
                : "text-muted-foreground hover:bg-secondary hover:text-foreground",
            )}
          >
            {item.label}
            {item.hint && (
              <span
                className={cn(
                  "ml-1.5 font-normal tabular-nums",
                  active ? "text-background/75" : "text-muted-foreground",
                )}
              >
                {item.hint}
              </span>
            )}
          </button>
        );
      })}
    </div>
  );
}
