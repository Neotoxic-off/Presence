"use client";

import { useEffect, useState } from "react";

/** Mirrors --transition-duration-base and --transition-duration-slow in app/motion.css. */
export const MOTION_BASE_MS = 200;
export const MOTION_SLOW_MS = 420;

/**
 * True for `durationMs` after mount, and again after each change of `value`.
 * Gate a CSS entrance on it: React moves a keyed node of a re-sorted list with
 * insertBefore, which restarts its animation, so the class must be gone by then.
 */
export function useEntrance(durationMs: number, value?: unknown): boolean {
  const [entering, setEntering] = useState(true);
  const [shownValue, setShownValue] = useState(value);
  if (!Object.is(value, shownValue)) {
    setShownValue(value);
    setEntering(true);
  }

  useEffect(() => {
    const timer = setTimeout(() => {
      setEntering(false);
    }, durationMs);
    return (): void => {
      clearTimeout(timer);
    };
  }, [durationMs, value]);

  return entering;
}
