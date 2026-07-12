"use client";

import { useEffect, useState } from "react";

import { cn } from "@/lib/utils";

interface GameCapsuleProps {
  appId: number;
  className?: string;
}

/**
 * Game artwork served by the backend, which downloads it from the Steam CDN
 * once and caches it in the data volume. Falls back to a quiet placeholder
 * block so rows stay aligned when no artwork exists.
 */
export function GameCapsule({ appId, className }: GameCapsuleProps) {
  const [failed, setFailed] = useState(false);

  useEffect(() => {
    setFailed(false);
  }, [appId]);

  if (failed) {
    return (
      <div
        aria-hidden
        className={cn(
          "flex shrink-0 items-center justify-center rounded-sm border border-border/60 bg-secondary/60 text-[10px] text-muted-foreground",
          className,
        )}
      >
        {appId}
      </div>
    );
  }

  return (
    // eslint-disable-next-line @next/next/no-img-element
    <img
      src={`/api/apps/${appId}/image`}
      alt=""
      loading="lazy"
      className={cn(
        "capsule-hover shrink-0 rounded-sm border border-border/60 object-cover",
        className,
      )}
      onError={() => setFailed(true)}
    />
  );
}
