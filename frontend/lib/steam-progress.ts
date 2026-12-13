// Steam progress of one account: level and card sets, privacy, the discovery
// queue, and live player counts. Mirrors backend/Api/ProgressEndpoints.cs and
// backend/Steam/Progress/*.cs.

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
  recordOf,
} from "@/lib/json-guards";

const PRIVACY_STATES = ["public", "friendsOnly", "private", "unknown"] as const;

export type PrivacyState = (typeof PRIVACY_STATES)[number];

export interface CardSetProgress {
  appId: number;
  name: string;
  /** Null when Steam's page shows cards but not a count Presence can read. */
  collected: number | null;
  total: number | null;
  complete: boolean;
  /** Level of the badge already crafted from this set, 0 when none. */
  badgeLevel: number;
}

/** Counts over every card set read, details for the closest ones. */
export interface CardSetSummary {
  complete: number;
  partial: number;
  closest: CardSetProgress[];
}

export interface CommunityBadge {
  completed: number;
  total: number;
}

export interface ProgressReport {
  level: number;
  /** Null when the badges page could not be read. */
  xp: number | null;
  /** XP at which the current level starts. */
  levelXp: number;
  nextLevelXp: number;
  xpToNextLevel: number | null;
  communityBadge: CommunityBadge | null;
  /** Null when the badges pages could not be read. */
  cardSets: CardSetSummary | null;
}

export interface PrivacyWarning {
  setting: string;
  feature: string;
  message: string;
}

export interface PrivacyReport {
  profile: PrivacyState;
  inventory: PrivacyState;
  gameDetails: PrivacyState;
  friends: PrivacyState;
  warnings: PrivacyWarning[];
  settingsUrl: string;
}

export interface DiscoveryRun {
  /** ISO date of the run. */
  at: string;
  queues: number;
  skipped: number;
  message: string;
}

export interface DiscoveryState {
  enabled: boolean;
  lastRun: DiscoveryRun | null;
}

/** Only an https link reaches an <a href>. */
function isHttpsUrl(value: unknown): value is string {
  return isString(value) && value.startsWith("https://");
}

const isProgressReport: Guard<ProgressReport> = objectOf<ProgressReport>({
  level: isNumber,
  xp: nullable(isNumber),
  levelXp: isNumber,
  nextLevelXp: isNumber,
  xpToNextLevel: nullable(isNumber),
  communityBadge: nullable(objectOf<CommunityBadge>({ completed: isNumber, total: isNumber })),
  cardSets: nullable(
    objectOf<CardSetSummary>({
      complete: isNumber,
      partial: isNumber,
      closest: arrayOf(
        objectOf<CardSetProgress>({
          appId: isNumber,
          name: isString,
          collected: nullable(isNumber),
          total: nullable(isNumber),
          complete: isBoolean,
          badgeLevel: isNumber,
        }),
      ),
    }),
  ),
});

const isPrivacyState = oneOf(PRIVACY_STATES);

const isPrivacyReport: Guard<PrivacyReport> = objectOf<PrivacyReport>({
  profile: isPrivacyState,
  inventory: isPrivacyState,
  gameDetails: isPrivacyState,
  friends: isPrivacyState,
  warnings: arrayOf(
    objectOf<PrivacyWarning>({ setting: isString, feature: isString, message: isString }),
  ),
  settingsUrl: isHttpsUrl,
});

const isDiscoveryRun: Guard<DiscoveryRun> = objectOf<DiscoveryRun>({
  at: isString,
  queues: isNumber,
  skipped: isNumber,
  message: isString,
});

const isDiscoveryState: Guard<DiscoveryState> = objectOf<DiscoveryState>({
  enabled: isBoolean,
  lastRun: nullable(isDiscoveryRun),
});

const isPlayerCounts = objectOf<{ counts: Record<string, number> }>({ counts: recordOf(isNumber) });

function accountUrl(username: string, path: string): string {
  return `/api/accounts/${encodeURIComponent(username)}/${path}`;
}

async function getJson<T>(url: string, guard: Guard<T>): Promise<T> {
  return readJson(await ensureOk(await fetch(url, { cache: "no-store" })), guard);
}

export function getProgress(username: string): Promise<ProgressReport> {
  return getJson(accountUrl(username, "progress"), isProgressReport);
}

export function getPrivacy(username: string): Promise<PrivacyReport> {
  return getJson(accountUrl(username, "privacy"), isPrivacyReport);
}

export function getDiscoveryState(username: string): Promise<DiscoveryState> {
  return getJson(accountUrl(username, "discovery-queue"), isDiscoveryState);
}

export async function setDiscoveryEnabled(
  username: string,
  enabled: boolean,
): Promise<DiscoveryState> {
  const response = await ensureOk(
    await fetch(accountUrl(username, "discovery-queue"), {
      method: "PUT",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ enabled }),
    }),
  );
  return readJson(response, isDiscoveryState);
}

/** Clears up to three queues; takes about a minute when Steam hands them all out. */
export async function clearDiscoveryQueue(username: string): Promise<DiscoveryRun> {
  const response = await ensureOk(
    await fetch(accountUrl(username, "discovery-queue/clear"), { method: "POST" }),
  );
  return readJson(response, isDiscoveryRun);
}

/** The backend reads at most this many games per request. */
export const MAX_PLAYER_COUNT_BATCH = 24;

/** Players right now by app id; games Steam did not answer for are absent. */
export async function getPlayerCounts(appIds: readonly number[]): Promise<Map<number, number>> {
  const wanted = [...new Set(appIds)].slice(0, MAX_PLAYER_COUNT_BATCH);
  if (wanted.length === 0) {
    return new Map();
  }
  const { counts } = await getJson(`/api/player-counts?appids=${wanted.join(",")}`, isPlayerCounts);
  return new Map(Object.entries(counts).map(([appId, players]) => [Number(appId), players]));
}

/** "12 k playing": short and approximate, it is a side note on a tile. */
export function formatPlayers(players: number): string {
  if (players < 1_000) {
    return `${players} playing`;
  }
  const [value, unit] = players < 1_000_000 ? [players / 1_000, "k"] : [players / 1_000_000, "M"];
  const shown = value < 10 ? value.toFixed(1).replace(/\.0$/, "") : Math.round(value).toString();
  return `${shown} ${unit} playing`;
}

/** Share of the current level done, 0-100; null when the XP is unknown. */
export function levelPercent(report: ProgressReport): number | null {
  if (report.xp === null || report.nextLevelXp <= report.levelXp) {
    return null;
  }
  const share = (report.xp - report.levelXp) / (report.nextLevelXp - report.levelXp);
  return Math.min(100, Math.max(0, share * 100));
}

const PRIVACY_LABELS: Record<PrivacyState, string> = {
  public: "Public",
  friendsOnly: "Friends only",
  private: "Private",
  unknown: "Unknown",
};

export function privacyLabel(state: PrivacyState): string {
  return PRIVACY_LABELS[state];
}

export function cardSetLabel(set: CardSetProgress): string {
  if (set.complete) {
    return set.total === null ? "Ready to craft" : `${set.total} / ${set.total} · ready to craft`;
  }
  return set.collected === null || set.total === null
    ? "Some cards · count unknown"
    : `${set.collected} / ${set.total} cards`;
}
