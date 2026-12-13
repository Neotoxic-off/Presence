import Link from "next/link";
import { ViewTransition } from "react";

import { cn } from "@/lib/utils";

type TileSize = "large" | "medium" | "small";

const TILE_WIDTHS: Record<TileSize, string> = {
  large: "w-[min(460px,85vw)]",
  medium: "w-[min(320px,75vw)]",
  small: "w-[min(300px,75vw)]",
};

const ART_HEIGHTS: Record<TileSize, string> = {
  large: "h-[min(258px,48vw)]",
  medium: "h-[min(180px,42vw)]",
  small: "h-[140px]",
};

const NAME_SIZES: Record<TileSize, string> = {
  large: "text-lg",
  medium: "text-base",
  small: "text-[15px]",
};

interface GameTileProps {
  /** Artwork filling the tile; decorative, the name says what it is. */
  art: React.ReactNode;
  /** Shown under the art, which often already carries the game's logo. */
  name: React.ReactNode;
  /** A second line under the name, e.g. the lead session's facts. */
  caption?: React.ReactNode;
  size?: TileSize;
  /** A live session: breathing dot in the chip, pink glow on hover and focus. */
  live?: boolean;
  /** Small dark chip over the bottom-left corner, e.g. "kestrel · 6.5 h today". */
  chip?: React.ReactNode;
  /** Pill over the top-right corner, e.g. FREE. */
  badge?: React.ReactNode;
  href?: string;
  /** Opens `href` in a new tab, as a store page. */
  external?: boolean;
  /** Position in its shelf: the tile rises in on mount, staggered by it. */
  index?: number;
  /** View-transition name shared with the page this tile opens, so the art morphs into it. */
  transitionName?: string;
}

/*
 * Hovered or focused, a tile lifts and its art lights up while its row-mates
 * dim. Only transform, filter and opacity move.
 */
const TILE =
  "game-tile group/tile flex shrink-0 flex-col gap-2 rounded-tile transition-[filter] duration-base ease-out-expo in-[.shelf-row:has(.game-tile:is(:hover,:focus-visible))]:[&:not(:hover,:focus-visible)]:brightness-60";

const ART_BOX =
  "relative block w-full rounded-tile transition-transform duration-[240ms] ease-out-expo motion-safe:group-hover/tile:-translate-y-1 motion-safe:group-hover/tile:scale-105 motion-safe:group-focus-visible/tile:-translate-y-1 motion-safe:group-focus-visible/tile:scale-105";

/* The glow sits on a pseudo-element whose opacity animates, not on box-shadow itself. */
const LIVE_GLOW =
  "after:pointer-events-none after:absolute after:inset-0 after:rounded-tile after:opacity-0 after:shadow-live after:transition-opacity after:duration-[240ms] group-hover/tile:after:opacity-100 group-focus-visible/tile:after:opacity-100";

const ART =
  "absolute inset-0 brightness-75 saturate-85 transition-[filter] duration-[240ms] ease-out-expo group-hover/tile:brightness-100 group-hover/tile:saturate-100 group-focus-visible/tile:brightness-100 group-focus-visible/tile:saturate-100 *:size-full *:rounded-none *:object-cover";

/** A rounded game tile over its art, as on a TV shelf, with its name underneath. */
export function GameTile({
  art,
  name,
  caption,
  size = "medium",
  live = false,
  chip,
  badge,
  href,
  external = false,
  index,
  transitionName,
}: GameTileProps): React.JSX.Element {
  const artBox = (
    <span className={cn(ART_BOX, ART_HEIGHTS[size], live && LIVE_GLOW)}>
      <span className="absolute inset-0 overflow-hidden rounded-tile bg-secondary">
        <span className={ART}>{art}</span>
        {chip && <span aria-hidden className="tile-scrim absolute inset-0" />}
      </span>
      {badge && <span className="absolute top-3 right-3">{badge}</span>}
      {chip && (
        <span className="absolute inset-x-3 bottom-3 flex">
          <span
            title={typeof chip === "string" ? chip : undefined}
            className="inline-flex min-w-0 items-center gap-2 rounded-full bg-background/80 px-3 py-1 text-[13px] text-foreground backdrop-blur-sm"
          >
            {live && <span aria-hidden className="live-dot" />}
            <span className="truncate">{chip}</span>
          </span>
        </span>
      )}
    </span>
  );

  const content = (
    <>
      {transitionName === undefined ? (
        artBox
      ) : (
        <ViewTransition name={transitionName} share="morph" default="none">
          {artBox}
        </ViewTransition>
      )}
      <span className="flex min-w-0 flex-col px-1 leading-tight">
        <span className={cn("truncate font-semibold", NAME_SIZES[size])}>{name}</span>
        {caption && (
          <span className="mt-1 line-clamp-2 text-[13px] text-muted-foreground tabular-nums">
            {caption}
          </span>
        )}
      </span>
    </>
  );

  const className = cn(TILE, TILE_WIDTHS[size], index !== undefined && "animate-rise");
  const style: React.CSSProperties | undefined = index === undefined ? undefined : { "--i": index };

  if (href === undefined) {
    return (
      <div className={className} style={style}>
        {content}
      </div>
    );
  }
  if (external) {
    return (
      <a href={href} target="_blank" rel="noreferrer" className={className} style={style}>
        {content}
      </a>
    );
  }
  return (
    <Link href={href} className={className} style={style}>
      {content}
    </Link>
  );
}

const NEUTRAL_BADGE = "bg-background/85 text-muted-foreground";

/** Mint = OK or a discount, peach = needs action, neutral = a plain fact. */
const BADGE_TONES = {
  mint: "bg-success text-background",
  peach: "bg-warning text-background",
  neutral: NEUTRAL_BADGE,
  // shortcut: alias of neutral, lavender is for meters only; drop it once steam-tab stops passing it.
  lavender: NEUTRAL_BADGE,
} as const;

interface TileBadgeProps {
  tone: keyof typeof BADGE_TONES;
  title?: string | undefined;
  children: React.ReactNode;
}

/** Small pill for tile corners: a solid status colour with dark text, or a quiet neutral one (all over 8:1). */
export function TileBadge({ tone, title, children }: TileBadgeProps): React.JSX.Element {
  return (
    <span
      title={title}
      className={cn(
        "inline-block rounded-full px-2.5 py-1 text-[13px] leading-none font-extrabold tracking-wide uppercase",
        BADGE_TONES[tone],
      )}
    >
      {children}
    </span>
  );
}

interface ShelfProps {
  id: string;
  title: React.ReactNode;
  /** Controls at the end of the title row. */
  actions?: React.ReactNode;
  children: React.ReactNode;
  className?: string;
}

/** A titled dashboard section: uppercase shelf title, then its content. */
export function Shelf({ id, title, actions, children, className }: ShelfProps): React.JSX.Element {
  return (
    <section aria-labelledby={id} className={cn("flex flex-col gap-3.5", className)}>
      <div className="flex flex-wrap items-center gap-x-3 gap-y-2">
        <h2 id={id} className="shelf-title flex flex-1 items-center gap-2 whitespace-nowrap">
          {title}
        </h2>
        {actions}
      </div>
      {children}
    </section>
  );
}
