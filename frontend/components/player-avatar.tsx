"use client";

import { useEffect, useState } from "react";

import { cn } from "@/lib/utils";

interface PlayerAvatarProps {
  username: string;
  name?: string | null;
  className?: string;
}

/** Steam avatar with an initial-letter fallback while offline / uncached. */
export function PlayerAvatar({ username, name, className }: PlayerAvatarProps) {
  const [failed, setFailed] = useState(false);

  useEffect(() => {
    setFailed(false);
  }, [username]);

  const initial = (name || username).charAt(0).toUpperCase();

  if (failed) {
    return (
      <div
        aria-hidden
        className={cn(
          "flex items-center justify-center rounded-full bg-secondary text-xs font-semibold text-muted-foreground",
          className,
        )}
      >
        {initial}
      </div>
    );
  }

  return (
    // eslint-disable-next-line @next/next/no-img-element
    <img
      src={`/api/players/${encodeURIComponent(username)}/avatar`}
      alt=""
      loading="lazy"
      className={cn("rounded-full object-cover", className)}
      onError={() => setFailed(true)}
    />
  );
}
