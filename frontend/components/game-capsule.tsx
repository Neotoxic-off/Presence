"use client";

import { useEffect, useState } from "react";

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
}: GameCapsuleProps) {
  // portrait: cover → cropped landscape → placeholder; landscape: capsule → placeholder
  const [attempt, setAttempt] = useState(0);

  useEffect(() => {
    setAttempt(0);
  }, [appId, variant]);

  const sources =
    variant === "portrait"
      ? [`/api/apps/${appId}/image?variant=portrait`, `/api/apps/${appId}/image`]
      : [`/api/apps/${appId}/image`];

  if (appId <= 0 || attempt >= sources.length) {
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
    // eslint-disable-next-line @next/next/no-img-element
    <img
      src={sources[attempt]}
      alt=""
      loading="lazy"
      className={cn("shrink-0 rounded-sm border border-border/60 object-cover", className)}
      onError={() => setAttempt((current) => current + 1)}
    />
  );
}
