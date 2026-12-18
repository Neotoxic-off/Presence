import { sectionFromQuery } from "@/lib/account-sections";
import { type AppNotification } from "@/lib/api";

/** The account page a notification opens, on its tab; null for an app-wide one. */
export function notificationHref(
  item: Pick<AppNotification, "username" | "section">,
): string | null {
  if (item.username === null) return null;
  const page = `/accounts/${encodeURIComponent(item.username)}`;
  const section = sectionFromQuery(item.section);
  return section === "overview" ? page : `${page}?tab=${section}`;
}

/** The notifications of one local calendar day, newest first. */
export interface NotificationDay {
  /** Stable key of the day, e.g. "2026-11-12" (month counted from 0). */
  key: string;
  /** "Today", "Yesterday", else e.g. "Mon, Dec 8". */
  label: string;
  items: AppNotification[];
}

const dayFormat = new Intl.DateTimeFormat("en", {
  weekday: "short",
  month: "short",
  day: "numeric",
});

function dayKey(date: Date): string {
  return `${date.getFullYear()}-${date.getMonth()}-${date.getDate()}`;
}

function dayLabel(date: Date, now: Date): string {
  const yesterday = new Date(now.getFullYear(), now.getMonth(), now.getDate() - 1);
  if (dayKey(date) === dayKey(now)) {
    return "Today";
  }
  return dayKey(date) === dayKey(yesterday) ? "Yesterday" : dayFormat.format(date);
}

/** Groups newest-first notifications by the local day they arrived; an unreadable date goes to "Earlier". */
export function groupByDay(items: readonly AppNotification[], now: Date): NotificationDay[] {
  const days: NotificationDay[] = [];

  for (const item of items) {
    const at = new Date(item.at);
    const valid = !Number.isNaN(at.getTime());
    const key = valid ? dayKey(at) : "earlier";
    const last = days.at(-1);

    if (last?.key === key) {
      last.items.push(item);
    } else {
      days.push({ key, label: valid ? dayLabel(at, now) : "Earlier", items: [item] });
    }
  }

  return days;
}

// Pictographs, skin tones, flags and the joiners that glue them; digits and "#" stay text.
const LEADING_EMOJI = /^[\p{Extended_Pictographic}\p{Emoji_Modifier}\p{Regional_Indicator}️‍\s]+/u;

/** "🎁 Free license added" reads "Free license added" in the app: the level icon replaces the emoji. Discord keeps it. */
export function displayTitle(title: string): string {
  return title.replace(LEADING_EMOJI, "") || title;
}

/** The bell badge: hidden at 0, capped at "99+". */
export function unreadBadge(count: number): string | null {
  if (count <= 0) {
    return null;
  }
  return count > 99 ? "99+" : String(count);
}
