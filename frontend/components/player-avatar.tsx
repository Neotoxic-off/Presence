"use client";

import Image from "next/image";
import { useState } from "react";

import { cn } from "@/lib/utils";

interface PlayerAvatarProps {
  username: string;
  name?: string | null;
  className?: string;
}

/** Steam avatar with an initial-letter fallback while offline / uncached. */
export function PlayerAvatar({ username, name, className }: PlayerAvatarProps): React.JSX.Element {
  // A failure belongs to one username: another one gets its own try.
  const [failedFor, setFailedFor] = useState<string | null>(null);
  const failed = failedFor === username;

  // A blank persona name falls back to the username too, not only a missing one.
  const initial = (name?.trim() ? name : username).charAt(0).toUpperCase();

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
    // Same-origin avatar the backend already caches: served as is, behind the session.
    <Image
      unoptimized
      src={`/api/players/${encodeURIComponent(username)}/avatar`}
      alt=""
      width={184}
      height={184}
      className={cn("rounded-full object-cover", className)}
      onError={() => {
        setFailedFor(username);
      }}
    />
  );
}
