"use client";

import * as React from "react";
import { useLayoutEffect, useRef } from "react";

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
  const listRef = useRef<HTMLDivElement>(null);
  const indicatorRef = useRef<HTMLSpanElement>(null);
  const tabRefs = useRef(new Map<T, HTMLButtonElement>());

  // The pill sits under the active tab and slides to the next one; before the
  // first measure (no JS yet) the active tab paints its own background.
  useLayoutEffect(() => {
    const list = listRef.current;
    const indicator = indicatorRef.current;
    const tab = tabRefs.current.get(value);
    if (!list || !indicator || !tab) return;

    const place = (): void => {
      indicator.style.width = `${tab.offsetWidth}px`;
      indicator.style.height = `${tab.offsetHeight}px`;
      indicator.style.transform = `translate(${tab.offsetLeft}px, ${tab.offsetTop}px)`;
    };

    place();
    // Flush the first position before transitions turn on, so the pill never slides in on mount.
    indicator.getBoundingClientRect();
    list.setAttribute("data-ready", "");
    // Labels change width when the font loads or a hint updates; the list's
    // padding and every earlier tab's width move the active tab too.
    const observer = new ResizeObserver(place);
    observer.observe(list);
    for (const item of tabRefs.current.values()) {
      observer.observe(item);
    }
    return (): void => {
      observer.disconnect();
    };
  }, [value]);

  function move(index: number, step: number): void {
    const target = items[(index + step + items.length) % items.length];
    if (target) {
      onChange(target.value);
      tabRefs.current.get(target.value)?.focus();
    }
  }

  return (
    <div
      ref={listRef}
      role="tablist"
      aria-label="Account sections"
      className={cn(
        // Edge-to-edge scroller on a phone so a long strip never widens the page.
        "group/tabs scroll-x relative -mx-4 flex items-center gap-1.5 px-4 py-1 sm:mx-0 sm:px-0",
        className,
      )}
    >
      <span
        ref={indicatorRef}
        aria-hidden
        className="absolute top-0 left-0 hidden rounded-full bg-foreground group-data-ready/tabs:block motion-safe:group-data-ready/tabs:transition-[transform,width] motion-safe:group-data-ready/tabs:duration-base motion-safe:group-data-ready/tabs:ease-out-expo"
      />
      {items.map((item, index) => {
        const active = item.value === value;
        return (
          <button
            key={item.value}
            ref={(node) => {
              if (!node) return;
              tabRefs.current.set(item.value, node);
              return (): void => {
                tabRefs.current.delete(item.value);
              };
            }}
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
              "relative shrink-0 rounded-full px-4 py-2 text-sm transition-colors duration-base",
              active
                ? "bg-foreground font-bold text-background group-data-ready/tabs:bg-transparent"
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
