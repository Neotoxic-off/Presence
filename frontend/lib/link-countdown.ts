/** What the QR dialog's ring shows while a code waits for its scan. */
export interface LinkCountdown {
  /** Whole seconds left, rounded up so "0:00" only shows once the code is gone. */
  readonly secondsLeft: number;
  /** Share of the code's lifetime still left, from 1 (just shown) to 0 (expired). */
  readonly fractionLeft: number;
  /** secondsLeft as "m:ss". */
  readonly label: string;
}

const MS_PER_SECOND = 1000;
const SECONDS_PER_MINUTE = 60;

function clockLabel(seconds: number): string {
  const minutes = Math.floor(seconds / SECONDS_PER_MINUTE);
  return `${minutes}:${String(seconds % SECONDS_PER_MINUTE).padStart(2, "0")}`;
}

/**
 * Time left on a QR sign-in that expires at `expiresAt` (ISO date) and was put on
 * screen at `shownAt`, both read against `now` (epoch ms). Null when the backend's
 * date does not parse. The backend's clock and this one may differ by a little.
 */
export function linkCountdown(
  expiresAt: string,
  shownAt: number,
  now: number,
): LinkCountdown | null {
  const deadline = Date.parse(expiresAt);
  if (Number.isNaN(deadline)) return null;

  const left = Math.max(0, deadline - now);
  const lifetime = deadline - shownAt;
  const secondsLeft = Math.ceil(left / MS_PER_SECOND);
  return {
    secondsLeft,
    fractionLeft: lifetime > 0 ? Math.min(1, left / lifetime) : 0,
    label: clockLabel(secondsLeft),
  };
}
