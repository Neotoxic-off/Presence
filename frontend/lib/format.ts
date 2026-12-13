export function formatHours(minutes: number): string {
  if (!minutes || minutes <= 0) {
    return "0 min";
  }
  if (minutes < 60) {
    return `${Math.round(minutes)} min`;
  }
  const hours = minutes / 60;
  if (hours < 10) {
    return `${hours.toFixed(1)} h`;
  }
  return `${Math.round(hours)} h`;
}

/** Money from the backend's minor units, e.g. 1234 + "EUR" → "€12.34". */
export function formatMoney(amountCents: number, currency: string): string {
  return new Intl.NumberFormat("en-US", { style: "currency", currency }).format(amountCents / 100);
}

const RELATIVE_UNITS: readonly [Intl.RelativeTimeFormatUnit, number, string][] = [
  ["year", 31_536_000, "y"],
  ["month", 2_592_000, "mo"],
  ["week", 604_800, "wk"],
  ["day", 86_400, "d"],
  ["hour", 3_600, "h"],
  ["minute", 60, "min"],
];

// Only for the words "yesterday" and "tomorrow": every other span uses the short units above.
const relativeDay = new Intl.RelativeTimeFormat("en", { numeric: "auto" });

const fullDate = new Intl.DateTimeFormat(undefined, { dateStyle: "medium", timeStyle: "short" });

/** "6 min ago", "yesterday", "in 4 d"; an unreadable date comes back as is. */
export function formatRelativeTime(iso: string, now: Date): string {
  const time = Date.parse(iso);
  if (Number.isNaN(time)) {
    return iso;
  }
  const seconds = (time - now.getTime()) / 1000;
  const unit = RELATIVE_UNITS.find(([, size]) => Math.abs(seconds) >= size);
  if (!unit) {
    return "now";
  }
  const [name, size, label] = unit;
  const count = Math.round(seconds / size);
  if (name === "day" && Math.abs(count) === 1) {
    return relativeDay.format(count, "day");
  }
  const span = `${Math.abs(count)} ${label}`;
  return count < 0 ? `${span} ago` : `in ${span}`;
}

/** The full date and time in the reader's locale, for a tooltip; an unreadable date comes back as is. */
export function formatFullDate(iso: string): string {
  const time = Date.parse(iso);
  return Number.isNaN(time) ? iso : fullDate.format(time);
}
