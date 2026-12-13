"use client";

import { useEffect, useState } from "react";

import { getPlayerCounts } from "@/lib/steam-progress";

/** Matches the backend cache: asking more often only gets the same numbers back. */
const REFRESH_MS = 10 * 60 * 1000;

/**
 * Live player counts of these games, refreshed every 10 minutes. A failed read
 * shows no count: the number is a side note, never worth an error on screen.
 */
export function usePlayerCounts(appIds: readonly number[]): ReadonlyMap<number, number> {
  const [counts, setCounts] = useState<ReadonlyMap<number, number>>(new Map());
  // A stable key, so an SSE push with the same games does not refetch.
  const key = [...new Set(appIds)].sort((a, b) => a - b).join(",");

  useEffect(() => {
    if (key === "") {
      return;
    }
    let current = true;
    const ids = key.split(",").map(Number);
    const load = (): void => {
      getPlayerCounts(ids).then(
        (next) => {
          if (current) {
            setCounts(next);
          }
        },
        () => {
          if (current) {
            setCounts(new Map());
          }
        },
      );
    };
    load();
    const timer = setInterval(load, REFRESH_MS);
    return (): void => {
      current = false;
      clearInterval(timer);
    };
  }, [key]);

  return counts;
}
