"use client";

import Image from "next/image";
import { useState } from "react";

import { cn } from "@/lib/utils";

interface GameCapsuleProps {
  appId: number;
  className?: string;
  /** portrait = 600x900 library cover (Steam library grid look). */
  variant?: "landscape" | "portrait";
  /** Shown on the placeholder when no artwork exists (defaults to the app id). */
  fallbackLabel?: string;
}

/**
 * Game artwork served by the backend, which downloads it from the Steam CDN
 * once and caches it in the data volume. Portrait covers that don't exist
 * fall back to the landscape capsule (cropped), then to a quiet placeholder
 * block so grids stay aligned when no artwork exists at all.
 */
export function GameCapsule({
  appId,
  className,
  variant = "landscape",
  fallbackLabel,
}: GameCapsuleProps): React.JSX.Element {
  // portrait: cover → cropped landscape → placeholder; landscape: capsule → placeholder
  // The failed attempts belong to one artwork: a new appId or variant starts over.
  const artwork = `${appId}:${variant}`;
  const [failures, setFailures] = useState({ artwork, attempt: 0 });
  const attempt = failures.artwork === artwork ? failures.attempt : 0;

  const sources =
    variant === "portrait"
      ? [`/api/apps/${appId}/image?variant=portrait`, `/api/apps/${appId}/image`]
      : [`/api/apps/${appId}/image`];

  const source = sources[attempt];
  if (appId <= 0 || source === undefined) {
    return (
      <div
        aria-hidden
        className={cn(
          "flex shrink-0 items-center justify-center rounded-sm border border-border/60 bg-secondary/60 p-2 text-center text-[10px] text-muted-foreground",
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
      width={variant === "portrait" ? 600 : 231}
      height={variant === "portrait" ? 900 : 87}
      className={cn("shrink-0 rounded-sm border border-border/60 object-cover", className)}
      onError={() => {
        setFailures({ artwork, attempt: attempt + 1 });
      }}
    />
  );
}
