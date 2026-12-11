"use client";

import Image from "next/image";
import { useState } from "react";

import { cn } from "@/lib/utils";

type Variant = "landscape" | "portrait" | "hero";

/** Intrinsic size of each artwork, so the browser reserves the right box. */
const SIZES: Record<Variant, { width: number; height: number }> = {
  landscape: { width: 231, height: 87 },
  portrait: { width: 600, height: 900 },
  hero: { width: 1920, height: 620 },
};

interface GameCapsuleProps {
  appId: number;
  className?: string;
  /** portrait = 600x900 library cover; hero = the wide library banner. */
  variant?: Variant;
  /** Shown on the placeholder when no artwork exists (defaults to the app id). */
  fallbackLabel?: string;
}

/**
 * Game artwork served by the backend, which downloads it from the Steam CDN
 * once and caches it in the data volume. Portrait covers and hero banners that
 * don't exist fall back to the landscape capsule (cropped), then to a quiet placeholder
 * block so grids stay aligned when no artwork exists at all.
 */
export function GameCapsule({
  appId,
  className,
  variant = "landscape",
  fallbackLabel,
}: GameCapsuleProps): React.JSX.Element {
  // portrait/hero: own artwork → cropped landscape → placeholder; landscape: capsule → placeholder
  // The failed attempts belong to one artwork: a new appId or variant starts over.
  const artwork = `${appId}:${variant}`;
  const [failures, setFailures] = useState({ artwork, attempt: 0 });
  const attempt = failures.artwork === artwork ? failures.attempt : 0;

  const landscape = `/api/apps/${appId}/image`;
  const sources =
    variant === "landscape" ? [landscape] : [`${landscape}?variant=${variant}`, landscape];

  const source = sources[attempt];
  if (appId <= 0 || source === undefined) {
    return (
      <div
        aria-hidden
        className={cn(
          "flex shrink-0 items-center justify-center rounded-[3px] bg-secondary p-2 text-center text-[10px] text-muted-foreground",
          className,
        )}
      >
        {appId > 0 ? (fallbackLabel ?? appId) : "—"}
      </div>
    );
  }

  return (
    // Same-origin artwork the backend already caches: served as is, behind the session.
    <Image
      unoptimized
      src={source}
      alt=""
      width={SIZES[variant].width}
      height={SIZES[variant].height}
      className={cn("shrink-0 rounded-[3px] object-cover", className)}
      onError={() => {
        setFailures({ artwork, attempt: attempt + 1 });
      }}
    />
  );
}
