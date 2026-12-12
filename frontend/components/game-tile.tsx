import Link from "next/link";

import { cn } from "@/lib/utils";

type TileSize = "large" | "medium" | "small";

const TILE_SIZES: Record<TileSize, string> = {
  large: "h-[min(258px,48vw)] w-[min(460px,85vw)]",
  medium: "h-[min(180px,42vw)] w-[min(320px,75vw)]",
  small: "h-[140px] w-[min(300px,75vw)]",
};

const NAME_SIZES: Record<TileSize, string> = {
  large: "text-[26px] uppercase sm:text-[34px]",
  medium: "text-xl uppercase sm:text-[22px]",
  small: "text-lg",
};

interface GameTileProps {
  /** Artwork filling the tile; decorative, the name says what it is. */
  art: React.ReactNode;
  name: React.ReactNode;
  size?: TileSize;
  /** Pink ring and glow of a live session. */
  live?: boolean;
  /** Small chip over the top-left corner, e.g. "kestrel · 6.5 h today". */
  chip?: React.ReactNode;
  /** Pill over the top-right corner, e.g. FREE. */
  badge?: React.ReactNode;
  href?: string;
  /** Opens `href` in a new tab, as a store page. */
  external?: boolean;
}

const TILE_BASE =
  "relative block shrink-0 overflow-hidden rounded-tile bg-secondary motion-safe:transition-transform motion-safe:duration-200";

const INTERACTIVE = "motion-safe:hover:-translate-y-1 motion-safe:focus-visible:-translate-y-1";

/** A rounded game tile over its art, as on a TV shelf. */
export function GameTile({
  art,
  name,
  size = "medium",
  live = false,
  chip,
  badge,
  href,
  external = false,
}: GameTileProps): React.JSX.Element {
  const className = cn(
    TILE_BASE,
    TILE_SIZES[size],
    live && "shadow-live",
    href !== undefined && INTERACTIVE,
  );

  const content = (
    <>
      <span className="absolute inset-0 *:size-full *:rounded-none *:object-cover">{art}</span>
      <span aria-hidden className="tile-scrim absolute inset-0" />
      {/* Chip and badge share the top row, so a long chip truncates instead of running under the badge. */}
      <span className="absolute inset-x-3 top-3 flex items-start justify-between gap-2">
        {chip && (
          <span
            title={typeof chip === "string" ? chip : undefined}
            className="min-w-0 truncate rounded-full bg-[rgb(20_12_28/0.78)] px-3 py-1 text-sm text-foreground backdrop-blur-sm"
          >
            {chip}
          </span>
        )}
        {badge && <span className="ml-auto shrink-0">{badge}</span>}
      </span>
      <span
        className={cn(
          "absolute right-4 bottom-3.5 left-4 line-clamp-2 leading-tight font-extrabold tracking-[0.03em] text-white [text-shadow:0_2px_14px_rgb(0_0_0/0.5)]",
          NAME_SIZES[size],
        )}
      >
        {name}
      </span>
    </>
  );

  if (href === undefined) {
    return <div className={className}>{content}</div>;
  }
  if (external) {
    return (
      <a href={href} target="_blank" rel="noreferrer" className={className}>
        {content}
      </a>
    );
  }
  return (
    <Link href={href} className={className}>
      {content}
    </Link>
  );
}

const BADGE_TONES = {
  live: "bg-live text-primary-foreground",
  mint: "bg-mint text-background",
  peach: "bg-peach text-background",
  lavender: "bg-lavender text-background",
} as const;

interface TileBadgeProps {
  tone: keyof typeof BADGE_TONES;
  title?: string | undefined;
  children: React.ReactNode;
}

/** Solid pastel pill with dark text (over 8:1), for tile corners. */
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
