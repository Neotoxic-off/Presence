"use client";

import { createContext, useEffect, useState } from "react";

import { listPending, pendingByUsername, type PendingCounts } from "@/lib/activity";

/** The backend re-reads Steam at most every 5 min; a minute keeps the badges close behind. */
const POLL_MS = 60_000;

const NO_COUNTS: ReadonlyMap<string, PendingCounts> = new Map();

/** The polled counts, for rows deep in a table; empty outside a provider. */
export const PendingContext = createContext(NO_COUNTS);

/** Pending counts of the running accounts, by lower-cased username; polled while mounted. */
export function usePending(): ReadonlyMap<string, PendingCounts> {
  const [pending, setPending] = useState(NO_COUNTS);

  useEffect(() => {
    let active = true;

    async function load(): Promise<void> {
      try {
        const list = await listPending();
        if (active) setPending(pendingByUsername(list));
      } catch {
        // Badges are a hint, not data: stale counts would mislead, so a failed read hides them.
        if (active) setPending(NO_COUNTS);
      }
    }

    void load();
    const timer = setInterval(() => void load(), POLL_MS);
    return (): void => {
      active = false;
      clearInterval(timer);
    };
  }, []);

  return pending;
}
