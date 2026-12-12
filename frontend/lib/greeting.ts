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
