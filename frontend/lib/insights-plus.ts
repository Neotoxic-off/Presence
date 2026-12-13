// Wishlist sales, recent playtime, patch notes and connection health of one account.
// Mirrors backend/Api/InsightsPlusEndpoints.cs and backend/Steam/Insights/*.cs.

import { ensureOk, readJson } from "@/lib/api";
import {
  arrayOf,
  type Guard,
  isBoolean,
  isNumber,
  isString,
  nullable,
  objectOf,
  oneOf,
} from "@/lib/json-guards";
import { getInsight } from "@/lib/steam-insights";

export interface WishlistGame {
  appId: number;
  name: string;
  discountPercent: number;
  /** Formatted in the account's own currency, null when Steam gave no price. */
  finalPrice: string | null;
  originalPrice: string | null;
  isFree: boolean;
}

export interface WishlistReport {
  wishlistCount: number;
  /** Deepest discount first. */
  onSale: WishlistGame[];
  /** ISO date of the read. */
  readAt: string;
}

export interface PlayedGame {
  appId: number;
  name: string;
  minutesTotal: number;
  minutesTwoWeeks: number;
  /** ISO date, null when Steam never recorded one. */
  lastPlayed: string | null;
}

export interface PlaytimeReport {
  games: PlayedGame[];
  ownedCount: number;
  readAt: string;
}

export const CONNECTION_STATES = ["Connected", "BackingOff", "Disconnected"] as const;

export type ConnectionState = (typeof CONNECTION_STATES)[number];

export interface TimelineSegment {
  state: ConnectionState;
  from: string;
  to: string;
}

export interface AccountHealthReport {
  status: string;
  /** Null before the first sample of the window. */
  uptimePercent: number | null;
  reconnects: number;
  disconnects: number;
  sessionConflicts: number;
  lastError: string | null;
  tokenState: string;
  tokenExpiresAt: number | null;
  lastClaimAt: string | null;
  lastInsightReadAt: string | null;
  windowStart: string;
  segments: TimelineSegment[];
}

/** One patch note, already stripped of HTML by the backend: render it as text only. */
export interface NewsItem {
  gid: string;
  title: string;
  url: string | null;
  date: string;
  summary: string;
}

export interface AppNews {
  appId: number;
  fetchedAt: string;
  items: NewsItem[];
}

export interface NewsHeadline {
  appId: number;
  gid: string;
  title: string;
  date: string;
}

const isWishlistReport: Guard<WishlistReport> = objectOf<WishlistReport>({
  wishlistCount: isNumber,
  onSale: arrayOf(
    objectOf<WishlistGame>({
      appId: isNumber,
      name: isString,
      discountPercent: isNumber,
      finalPrice: nullable(isString),
      originalPrice: nullable(isString),
      isFree: isBoolean,
    }),
  ),
  readAt: isString,
});

const isPlaytimeReport: Guard<PlaytimeReport> = objectOf<PlaytimeReport>({
  games: arrayOf(
    objectOf<PlayedGame>({
      appId: isNumber,
      name: isString,
      minutesTotal: isNumber,
      minutesTwoWeeks: isNumber,
      lastPlayed: nullable(isString),
    }),
  ),
  ownedCount: isNumber,
  readAt: isString,
});

const isHealthReport: Guard<AccountHealthReport> = objectOf<AccountHealthReport>({
  status: isString,
  uptimePercent: nullable(isNumber),
  reconnects: isNumber,
  disconnects: isNumber,
  sessionConflicts: isNumber,
  lastError: nullable(isString),
  tokenState: isString,
  tokenExpiresAt: nullable(isNumber),
  lastClaimAt: nullable(isString),
  lastInsightReadAt: nullable(isString),
  windowStart: isString,
  segments: arrayOf(
    objectOf<TimelineSegment>({ state: oneOf(CONNECTION_STATES), from: isString, to: isString }),
  ),
});

const isAppNews: Guard<AppNews> = objectOf<AppNews>({
  appId: isNumber,
  fetchedAt: isString,
  items: arrayOf(
    objectOf<NewsItem>({
      gid: isString,
      title: isString,
      url: nullable(isString),
      date: isString,
      summary: isString,
    }),
  ),
});

const isHeadlines: Guard<NewsHeadline[]> = arrayOf(
  objectOf<NewsHeadline>({ appId: isNumber, gid: isString, title: isString, date: isString }),
);

export function getWishlist(username: string): Promise<WishlistReport> {
  return getInsight(username, "wishlist", isWishlistReport);
}

export function getPlaytime(username: string): Promise<PlaytimeReport> {
  return getInsight(username, "playtime", isPlaytimeReport);
}

export function getHealth(username: string): Promise<AccountHealthReport> {
  return getInsight(username, "health", isHealthReport);
}

/** The latest patch note of every game Presence watches. */
export async function getNewsHeadlines(): Promise<NewsHeadline[]> {
  return readJson(await ensureOk(await fetch("/api/news", { cache: "no-store" })), isHeadlines);
}

export async function getNews(appId: string): Promise<AppNews> {
  const response = await fetch(`/api/news/${encodeURIComponent(appId)}`, { cache: "no-store" });
  return readJson(await ensureOk(response), isAppNews);
}

/** A game counts as updated for a week after its latest patch note. */
const UPDATED_FOR_MS = 7 * 86_400_000;

/** The games whose latest patch note is under a week old. */
export function updatedAppIds(headlines: readonly NewsHeadline[], nowMs: number): Set<number> {
  return new Set(
    headlines
      .filter((headline) => nowMs - Date.parse(headline.date) < UPDATED_FOR_MS)
      .map((headline) => headline.appId),
  );
}

/** Only an https link reaches an <a href>: never a script or plain-http URL. */
export function safeNewsUrl(url: string | null): string | null {
  return url?.startsWith("https://") ? url : null;
}

export type PlaytimeOrder = "recent" | "total";

function lastPlayedMs(game: PlayedGame): number {
  return game.lastPlayed === null ? 0 : Date.parse(game.lastPlayed) || 0;
}

/** Most recently played first, or most hours first; a copy, the input stays as is. */
export function sortGames(games: readonly PlayedGame[], order: PlaytimeOrder): PlayedGame[] {
  return [...games].sort((a, b) =>
    order === "recent" ? lastPlayedMs(b) - lastPlayedMs(a) : b.minutesTotal - a.minutesTotal,
  );
}

/** "-75 %", or "Free" at 100 % off. */
export function discountLabel(game: WishlistGame): string {
  return game.isFree ? "Free" : `-${game.discountPercent} %`;
}

export function formatUptime(percent: number | null): string {
  return percent === null ? "—" : `${percent.toFixed(1)} %`;
}

export interface TimelineBar {
  key: string;
  state: ConnectionState;
  /** Where the segment starts and how long it lasts, in percent of the window. */
  left: number;
  width: number;
}

/** Places each segment on a bar spanning the window, from its start to now. */
export function timelineBars(
  segments: readonly TimelineSegment[],
  windowStart: string,
  nowMs: number,
): TimelineBar[] {
  const start = Date.parse(windowStart);
  const span = nowMs - start;
  if (!(span > 0)) {
    return [];
  }
  const percentOf = (iso: string): number =>
    Math.min(100, Math.max(0, ((Date.parse(iso) - start) / span) * 100));
  return segments.map((segment) => ({
    key: segment.from,
    state: segment.state,
    left: percentOf(segment.from),
    width: percentOf(segment.to) - percentOf(segment.from),
  }));
}
