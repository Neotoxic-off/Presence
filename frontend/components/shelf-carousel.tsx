"use client";

import { useEffect, useId, useRef, useState } from "react";
import { ChevronLeft, ChevronRight } from "lucide-react";

import { shelfEdges, type ShelfEdges } from "@/lib/shelf-scroll";
import { cn } from "@/lib/utils";

interface ShelfCarouselProps {
  /** Accessible name of the list. */
  label: string;
  children: React.ReactNode;
}

/**
 * A shelf row paged with Steam-style arrows on its sides. The row still
 * scrolls by wheel, touch and keyboard; the arrows only show while there is
 * more to see on their side.
 */
export function ShelfCarousel({ label, children }: ShelfCarouselProps): React.JSX.Element {
  const listId = useId();
  const listRef = useRef<HTMLUListElement>(null);
  const [edges, setEdges] = useState<ShelfEdges>({ atStart: true, atEnd: true });

  useEffect(() => {
    const list = listRef.current;
    if (list === null) return;
    const update = (): void => {
      setEdges(shelfEdges(list.scrollLeft, list.clientWidth, list.scrollWidth));
    };
    update();
    list.addEventListener("scroll", update, { passive: true });
    const observer = new ResizeObserver(update);
    observer.observe(list);
    for (const item of list.children) observer.observe(item);
    return (): void => {
      list.removeEventListener("scroll", update);
      observer.disconnect();
    };
  }, [children]);

  const page = (direction: -1 | 1): void => {
    const list = listRef.current;
    if (list === null) return;
    list.scrollBy({ left: direction * list.clientWidth });
  };

  return (
    <div className="group/carousel relative">
      <ul
        id={listId}
        ref={listRef}
        aria-label={label}
        className="shelf-row shelf-row-paged items-start"
      >
        {children}
      </ul>
      <CarouselArrow
        side="previous"
        hidden={edges.atStart}
        list={listId}
        label={label}
        onClick={() => {
          page(-1);
        }}
      />
      <CarouselArrow
        side="next"
        hidden={edges.atEnd}
        list={listId}
        label={label}
        onClick={() => {
          page(1);
        }}
      />
    </div>
  );
}

interface CarouselArrowProps {
  side: "previous" | "next";
  hidden: boolean;
  /** Id of the list it pages. */
  list: string;
  /** The list's accessible name, for the arrow's own. */
  label: string;
  onClick: () => void;
}

function CarouselArrow({
  side,
  hidden,
  list,
  label,
  onClick,
}: CarouselArrowProps): React.JSX.Element | null {
  if (hidden) return null;
  const Icon = side === "previous" ? ChevronLeft : ChevronRight;
  return (
    <button
      type="button"
      aria-label={`${side === "previous" ? "Previous" : "Next"} ${label.toLowerCase()}`}
      aria-controls={list}
      onClick={onClick}
      className={cn(
        "absolute top-[42%] z-10 flex h-24 w-11 -translate-y-1/2 items-center justify-center rounded-md bg-secondary text-foreground",
        "opacity-60 transition-[opacity,background-color] duration-150 group-hover/carousel:opacity-100 hover:bg-accent",
        "focus-visible:opacity-100 focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-white",
        side === "previous" ? "right-full mr-3" : "left-full ml-3",
      )}
    >
      <Icon aria-hidden className="size-7" strokeWidth={2.5} />
    </button>
  );
}
