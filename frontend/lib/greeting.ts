const MORNING_STARTS = 5;
const AFTERNOON_STARTS = 12;
const EVENING_STARTS = 18;

/** Time-of-day greeting for the dashboard headline, in the browser's local time. */
export function greeting(now: Date): string {
  const hour = now.getHours();
  if (hour >= MORNING_STARTS && hour < AFTERNOON_STARTS) {
    return "Good morning.";
  }
  if (hour >= AFTERNOON_STARTS && hour < EVENING_STARTS) {
    return "Good afternoon.";
  }
  return "Good evening.";
}

/** The headline's second line: how many accounts are in-game right now. */
export function inGameHeadline(inGame: number, total: number): string {
  if (total === 0) {
    return "No accounts yet.";
  }
  if (inGame === 0) {
    return "No account is in-game.";
  }
  return inGame === 1 ? "1 account is in-game." : `${inGame} accounts are in-game.`;
}
