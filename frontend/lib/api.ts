import { demoAchievements, isDemoAccount } from "@/lib/demo";
import {
  arrayOf,
  type Guard,
  isBoolean,
  isNumber,
  isRecord,
  isString,
  nullable,
  objectOf,
  oneOf,
  optional,
  recordOf,
} from "@/lib/json-guards";

/** Mirrors CustomGameTitle.MaxLength in backend/Api/CustomGameTitle.cs. */
export const CUSTOM_GAME_TITLE_MAX_LENGTH = 64;

/** Mirrors WorkerStatus in backend/Steam/WorkerStatus.cs. */
const ACCOUNT_STATUSES = [
  "Stopped",
  "Connecting",
  "Authenticating",
  "InGame",
  "Paused",
  "PlayingElsewhere",
  "InUseElsewhere",
  "Error",
] as const;

export type AccountStatus = (typeof ACCOUNT_STATUSES)[number];

export interface GamePlaytime {
  appId: number;
  minutes: number;
  name: string | null;
}

export interface DailyPlaytime {
  date: string;
  minutes: number;
}

export interface ConnectionCounters {
  connects: number;
  auths: number;
  disconnects: number;
  sessionConflicts: number;
}

const BEHAVIOR_PROFILES = ["Custom", "Human", "Nerd", "Shared"] as const;

export type BehaviorProfile = (typeof BEHAVIOR_PROFILES)[number];

/** Progress of a "do X n times" achievement; null when it is a one-shot flag. */
export interface AchievementCounter {
  current: number;
  min: number;
  max: number;
}

export interface Achievement {
  apiName: string;
  name: string;
  description: string | null;
  icon: string | null;
  iconGray: string | null;
  hidden: boolean;
  unlocked: boolean;
  /** Unix seconds, null while locked. */
  unlockedAt: number | null;
  /** Share of owners holding it — null when Steam publishes no rate. */
  globalPercent: number | null;
  counter: AchievementCounter | null;
}

export interface AchievementProgress {
  unlocked: number;
  total: number;
  pinned: Achievement | null;
}

export interface AchievementList {
  /** False while the worker is stopped or has not read the schema yet. */
  ready: boolean;
  /** Whether a worker is live, which tells "still loading" from "unreadable". */
  connected: boolean;
  pinnedAchievement: string | null;
  achievements: Achievement[];
}

export interface Account {
  username: string;
  personaName: string | null;
  personaState: string | null;
  appId: number;
  extraAppIds: number[];
  gameName: string | null;
  hasPassword: boolean;
  autoStart: boolean;
  humanizeHours: number;
  profile: BehaviorProfile;
  richPresence: Record<string, string> | null;
  hasSharedSecret: boolean;
  /** True when this account posts to its own Discord webhook instead of the global one. */
  hasDiscordWebhook: boolean;
  goalHours: number;
  /** Target emulated hours per announced app, keyed by app id. */
  goalHoursByApp: Record<string, number>;
  manuallyPaused: boolean;
  status: AccountStatus;
  lastError: string | null;
  emulatedMinutes: number;
  steamPlaytimeMinutes: number | null;
  emulatedByGame: GamePlaytime[];
  daily: DailyPlaytime[];
  counters: ConnectionCounters;
  pinnedAchievement: string | null;
  /** Counts + the pinned achievement; null when the game has none or is offline. */
  achievements: AchievementProgress | null;
  /** Health of the stored refresh token — drives the "needs re-auth" warnings. */
  tokenState: TokenState;
  /** Unix seconds, null when no token is stored or its expiry is unreadable. */
  tokenExpiresAt: number | null;
  /** Text shown on the Steam profile as the game played; null = off. */
  customGameTitle: string | null;
  /** What the live Steam session reports; null until a worker has run. */
  health: AccountHealth | null;
  /** Card-drop farming: announces the games with trading cards left to drop. */
  farmCards: boolean;
  /** Games still dropping cards at the last badges read; null until read. */
  cardDrops: CardDropGame[] | null;
}

/** Each field stays null until Steam has sent it this run. */
export interface AccountHealth {
  walletCents: number | null;
  walletCurrency: string | null;
  vacBannedApps: number[] | null;
  isLimited: boolean | null;
}

export interface CardDropGame {
  appId: number;
  dropsRemaining: number;
}

const TOKEN_STATES = ["missing", "ok", "expiring", "expired"] as const;

export type TokenState = (typeof TOKEN_STATES)[number];

/** Request body: JSON.stringify leaves out the fields set to undefined. */
export interface AccountInput {
  username?: string | undefined;
  password?: string | undefined;
  guardCode?: string | undefined;
  appId?: number;
  extraAppIds?: number[];
  gameName?: string | undefined;
  autoStart?: boolean;
  humanizeHours?: number;
  profile?: BehaviorProfile;
  richPresence?: Record<string, string>;
  sharedSecret?: string | undefined;
  goalHours?: number;
  /** Replaces the whole per-app goal map; app id → hours, 0 removes the goal. */
  goalHoursByApp?: Record<string, number>;
  /** Per-account Discord webhook; "" clears it back to the global one. */
  discordWebhookUrl?: string | undefined;
  /** Profile "playing" text, max 64 chars; "" turns it off. */
  customGameTitle?: string;
  farmCards?: boolean;
}

export interface FreeLicenseResult {
  ok: boolean;
  granted: number[];
  message: string;
  /**
   * Giveaways that could not be claimed from here: a "free to keep" promo with
   * no free package listed on the store.
   */
  storeOnly?: number[] | null;
}

export interface FreeGame {
  appId: number;
  name: string;
  /** True for plain free-to-play; false means a limited "free to keep" promo. */
  permanentlyFree: boolean;
  /** ISO date this game first showed up as free. */
  firstSeen: string;
  /** Free package the store grants for a promo; null = no free package listed. */
  packageId?: number | null;
}

export interface FreeGamesResponse {
  games: FreeGame[];
  lastRefresh: string | null;
  /** Claim every newly-spotted free game on all running accounts, unattended. */
  autoClaim: boolean;
}

/** A giveaway on another launcher. Alert only: claim it on the store page. */
export interface StoreGiveaway {
  key: string;
  store: string;
  title: string;
  url: string;
  imageUrl: string | null;
  startDate: string;
  endDate: string;
  /** Listed by the store but not started yet. */
  upcoming: boolean;
}

export interface ImportOutcome {
  username: string;
  status: "created" | "skipped";
  detail: string | null;
}

export interface ImportResponse {
  created: number;
  skipped: number;
  results: ImportOutcome[];
}

export interface AppSearchResult {
  appId: number;
  name: string;
}

export interface CatalogEntry {
  appId: number;
  name: string;
}

export interface CatalogPage {
  total: number;
  page: number;
  pageSize: number;
  items: CatalogEntry[];
}

export interface ActivityEvent {
  timestamp: string;
  username: string;
  level: string;
  message: string;
}

export interface RestoreResult {
  restored: number;
}

export const isBehaviorProfile: Guard<BehaviorProfile> = oneOf(BEHAVIOR_PROFILES);

const isAchievement = objectOf<Achievement>({
  apiName: isString,
  name: isString,
  description: nullable(isString),
  icon: nullable(isString),
  iconGray: nullable(isString),
  hidden: isBoolean,
  unlocked: isBoolean,
  unlockedAt: nullable(isNumber),
  globalPercent: nullable(isNumber),
  counter: nullable(
    objectOf<AchievementCounter>({ current: isNumber, min: isNumber, max: isNumber }),
  ),
});

const isAccount = objectOf<Account>({
  username: isString,
  personaName: nullable(isString),
  personaState: nullable(isString),
  appId: isNumber,
  extraAppIds: arrayOf(isNumber),
  gameName: nullable(isString),
  hasPassword: isBoolean,
  autoStart: isBoolean,
  humanizeHours: isNumber,
  profile: isBehaviorProfile,
  richPresence: nullable(recordOf(isString)),
  hasSharedSecret: isBoolean,
  hasDiscordWebhook: isBoolean,
  goalHours: isNumber,
  goalHoursByApp: recordOf(isNumber),
  manuallyPaused: isBoolean,
  status: oneOf(ACCOUNT_STATUSES),
  lastError: nullable(isString),
  emulatedMinutes: isNumber,
  steamPlaytimeMinutes: nullable(isNumber),
  emulatedByGame: arrayOf(
    objectOf<GamePlaytime>({ appId: isNumber, minutes: isNumber, name: nullable(isString) }),
  ),
  daily: arrayOf(objectOf<DailyPlaytime>({ date: isString, minutes: isNumber })),
  counters: objectOf<ConnectionCounters>({
    connects: isNumber,
    auths: isNumber,
    disconnects: isNumber,
    sessionConflicts: isNumber,
  }),
  pinnedAchievement: nullable(isString),
  achievements: nullable(
    objectOf<AchievementProgress>({
      unlocked: isNumber,
      total: isNumber,
      pinned: nullable(isAchievement),
    }),
  ),
  tokenState: oneOf(TOKEN_STATES),
  tokenExpiresAt: nullable(isNumber),
  customGameTitle: nullable(isString),
  health: nullable(
    objectOf<AccountHealth>({
      walletCents: nullable(isNumber),
      walletCurrency: nullable(isString),
      vacBannedApps: nullable(arrayOf(isNumber)),
      isLimited: nullable(isBoolean),
    }),
  ),
  farmCards: isBoolean,
  cardDrops: nullable(
    arrayOf(objectOf<CardDropGame>({ appId: isNumber, dropsRemaining: isNumber })),
  ),
});

/** Validates a pushed or fetched account list. */
export const isAccountList: Guard<Account[]> = arrayOf(isAccount);

const isActivityEvents = arrayOf(
  objectOf<ActivityEvent>({
    timestamp: isString,
    username: isString,
    level: isString,
    message: isString,
  }),
);

const isAppSearchResults = arrayOf(objectOf<AppSearchResult>({ appId: isNumber, name: isString }));

const isCatalogPage = objectOf<CatalogPage>({
  total: isNumber,
  page: isNumber,
  pageSize: isNumber,
  items: arrayOf(objectOf<CatalogEntry>({ appId: isNumber, name: isString })),
});

const isAchievementList = objectOf<AchievementList>({
  ready: isBoolean,
  connected: isBoolean,
  pinnedAchievement: nullable(isString),
  achievements: arrayOf(isAchievement),
});

const isFreeLicenseResult = objectOf<FreeLicenseResult>({
  ok: isBoolean,
  granted: arrayOf(isNumber),
  message: isString,
  storeOnly: optional(nullable(arrayOf(isNumber))),
});

const isFreeGamesResponse = objectOf<FreeGamesResponse>({
  games: arrayOf(
    objectOf<FreeGame>({
      appId: isNumber,
      name: isString,
      permanentlyFree: isBoolean,
      firstSeen: isString,
      packageId: optional(nullable(isNumber)),
    }),
  ),
  lastRefresh: nullable(isString),
  autoClaim: isBoolean,
});

const isStoreGiveaways = arrayOf(
  objectOf<StoreGiveaway>({
    key: isString,
    store: isString,
    title: isString,
    url: isString,
    imageUrl: nullable(isString),
    startDate: isString,
    endDate: isString,
    upcoming: isBoolean,
  }),
);

const isImportResponse = objectOf<ImportResponse>({
  created: isNumber,
  skipped: isNumber,
  results: arrayOf(
    objectOf<ImportOutcome>({
      username: isString,
      status: oneOf(["created", "skipped"]),
      detail: nullable(isString),
    }),
  ),
});

const isRestoreResult = objectOf<RestoreResult>({ restored: isNumber });

const BASE = "/api/accounts";

function errorMessageOf(body: unknown): string | null {
  return isRecord(body) && isString(body["error"]) && body["error"] !== "" ? body["error"] : null;
}

async function ensureOk(response: Response): Promise<Response> {
  if (response.status === 401 && typeof window !== "undefined") {
    // Missing, expired or revoked session: clear the cookie so the login page is reachable
    // (proxy.ts redirects cookie-holders away from /login), then go there.
    await fetch("/auth/logout", { method: "POST" }).catch(() => undefined);
    // Full page load on purpose: every piece of client state goes once the session is gone.
    window.location.replace(new URL("/login", window.location.origin));
    throw new Error("Signed out: invalid admin key");
  }
  if (!response.ok) {
    // A non-JSON error page keeps the status line as the message.
    const body: unknown = await response.json().catch(() => null);
    throw new Error(errorMessageOf(body) ?? `${response.status} ${response.statusText}`);
  }
  return response;
}

async function readJson<T>(response: Response, guard: Guard<T>): Promise<T> {
  const body: unknown = await response.json();
  if (!guard(body)) {
    throw new Error(`Unexpected response shape from ${response.url}`);
  }
  return body;
}

export async function listAccounts(): Promise<Account[]> {
  const response = await ensureOk(await fetch(BASE, { cache: "no-store" }));
  return readJson(response, isAccountList);
}

export async function listEvents(limit = 50): Promise<ActivityEvent[]> {
  const response = await ensureOk(await fetch(`/api/events?limit=${limit}`, { cache: "no-store" }));
  return readJson(response, isActivityEvents);
}

export async function searchApps(query: string): Promise<AppSearchResult[]> {
  const response = await ensureOk(
    await fetch(`/api/apps/search?query=${encodeURIComponent(query)}`, {
      cache: "no-store",
    }),
  );
  return readJson(response, isAppSearchResults);
}

export async function browseCatalog(query: string, page = 0, pageSize = 60): Promise<CatalogPage> {
  const params = new URLSearchParams({
    query,
    page: String(page),
    pageSize: String(pageSize),
  });
  const response = await ensureOk(
    await fetch(`/api/apps/catalog?${params.toString()}`, { cache: "no-store" }),
  );
  return readJson(response, isCatalogPage);
}

export async function createAccount(input: AccountInput): Promise<void> {
  await ensureOk(
    await fetch(BASE, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(input),
    }),
  );
}

export async function updateAccount(username: string, input: AccountInput): Promise<void> {
  if (isDemoAccount(username)) {
    return; // demo account: nothing to call
  }

  await ensureOk(
    await fetch(`${BASE}/${encodeURIComponent(username)}`, {
      method: "PUT",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(input),
    }),
  );
}

export async function deleteAccount(username: string): Promise<void> {
  if (isDemoAccount(username)) {
    return; // demo account: nothing to call
  }

  await ensureOk(
    await fetch(`${BASE}/${encodeURIComponent(username)}`, {
      method: "DELETE",
    }),
  );
}

export async function startAccount(username: string): Promise<void> {
  if (isDemoAccount(username)) {
    return; // demo account: nothing to call
  }

  await ensureOk(
    await fetch(`${BASE}/${encodeURIComponent(username)}/start`, {
      method: "POST",
    }),
  );
}

export async function stopAccount(username: string): Promise<void> {
  if (isDemoAccount(username)) {
    return; // demo account: nothing to call
  }

  await ensureOk(
    await fetch(`${BASE}/${encodeURIComponent(username)}/stop`, {
      method: "POST",
    }),
  );
}

export async function pauseAccount(username: string): Promise<void> {
  if (isDemoAccount(username)) {
    return; // demo account: nothing to call
  }

  await ensureOk(
    await fetch(`${BASE}/${encodeURIComponent(username)}/pause`, {
      method: "POST",
    }),
  );
}

export async function listAchievements(username: string): Promise<AchievementList> {
  if (isDemoAccount(username)) {
    return demoAchievements();
  }

  const response = await ensureOk(
    await fetch(`${BASE}/${encodeURIComponent(username)}/achievements`, {
      cache: "no-store",
    }),
  );
  return readJson(response, isAchievementList);
}

/** Pass null to unpin. */
export async function pinAchievement(username: string, apiName: string | null): Promise<void> {
  if (isDemoAccount(username)) {
    return; // demo account: nothing to call
  }

  await ensureOk(
    await fetch(`${BASE}/${encodeURIComponent(username)}/pin`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ apiName }),
    }),
  );
}

export async function resumeAccount(username: string): Promise<void> {
  if (isDemoAccount(username)) {
    return; // demo account: nothing to call
  }

  await ensureOk(
    await fetch(`${BASE}/${encodeURIComponent(username)}/resume`, {
      method: "POST",
    }),
  );
}

/**
 * Claims the free-to-play licenses of the given apps (default: the announced
 * games) on the live session. Only these ids are requested — Steam grants the
 * ones that are actually free.
 */
export async function claimFreeLicenses(
  username: string,
  appIds?: number[],
): Promise<FreeLicenseResult> {
  if (isDemoAccount(username)) {
    return { ok: true, granted: [], message: "Demo account — nothing was sent to Steam." };
  }

  const response = await ensureOk(
    await fetch(`${BASE}/${encodeURIComponent(username)}/licenses`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ appIds: appIds ?? null }),
    }),
  );
  return readJson(response, isFreeLicenseResult);
}

export async function listFreeGames(): Promise<FreeGamesResponse> {
  const response = await ensureOk(await fetch("/api/free-games", { cache: "no-store" }));
  return readJson(response, isFreeGamesResponse);
}

export async function listOtherStoreGiveaways(): Promise<StoreGiveaway[]> {
  const response = await ensureOk(await fetch("/api/free-games/other", { cache: "no-store" }));
  return readJson(response, isStoreGiveaways);
}

/** Runs a sweep now instead of waiting for the next cycle (takes ~1 min). */
export async function refreshFreeGames(): Promise<FreeGamesResponse> {
  const response = await ensureOk(await fetch("/api/free-games/refresh", { method: "POST" }));
  return readJson(response, isFreeGamesResponse);
}

/**
 * Turns unattended claiming on or off. Once on, every sweep that finds a new
 * free game claims it on all running accounts without anyone clicking.
 */
export async function setFreeGamesAutoClaim(enabled: boolean): Promise<FreeGamesResponse> {
  const response = await ensureOk(
    await fetch("/api/free-games/auto-claim", {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ enabled }),
    }),
  );
  return readJson(response, isFreeGamesResponse);
}

/** Claims every currently-free game on one running account. */
export async function claimFreeGames(username: string): Promise<FreeLicenseResult> {
  if (isDemoAccount(username)) {
    return { ok: true, granted: [], message: "Demo account — nothing was sent to Steam." };
  }

  const response = await ensureOk(
    await fetch("/api/free-games/claim", {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ username }),
    }),
  );
  return readJson(response, isFreeLicenseResult);
}

/** Bulk creation from pasted CSV lines and/or maFiles. */
export async function importAccounts(text: string, autoStart: boolean): Promise<ImportResponse> {
  const response = await ensureOk(
    await fetch(`${BASE}/import`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ text, autoStart }),
    }),
  );
  return readJson(response, isImportResponse);
}

/** Uploads a backup zip; the backend stops the workers, restores and restarts. */
export async function restoreBackup(file: File): Promise<RestoreResult> {
  const response = await ensureOk(
    await fetch("/api/restore", {
      method: "POST",
      headers: { "Content-Type": "application/zip" },
      body: file,
    }),
  );
  return readJson(response, isRestoreResult);
}
