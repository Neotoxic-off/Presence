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
import type { SetupState } from "@/lib/setup";
import {
  isMe,
  isTemporaryPassword,
  isUser,
  isUserList,
  type Me,
  type Role,
  type TemporaryPassword,
  type User,
} from "@/lib/users";

/** Mirrors CustomGameTitle.MaxLength in backend/Api/CustomGameTitle.cs. */
export const CUSTOM_GAME_TITLE_MAX_LENGTH = 64;

/** Mirrors WorkerStatus in backend/Steam/WorkerStatus.cs. */
export const ACCOUNT_STATUSES = [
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

/** "auto" switches between Online and Away like a human; the others are fixed. */
const ONLINE_STATUSES = ["auto", "online", "away", "invisible", "offline"] as const;

export type OnlineStatus = (typeof ONLINE_STATUSES)[number];

const LINK_STATUSES = ["pending", "linked", "expired", "failed"] as const;

export type LinkStatus = (typeof LINK_STATUSES)[number];

/** A QR sign-in waiting for the Steam mobile app to scan it. */
export interface LinkStart {
  id: string;
  /** data:image/png;base64 URL. */
  qrImage: string;
  /** ISO date. */
  expiresAt: string;
}

/** Where a QR sign-in stands. Steam rotates the code, so qrImage can change between polls. */
export interface LinkProgress {
  status: LinkStatus;
  qrImage: string | null;
  username: string | null;
  error: string | null;
}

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
  autoStart: boolean;
  humanizeHours: number;
  profile: BehaviorProfile;
  onlineStatus: OnlineStatus;
  richPresence: Record<string, string> | null;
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
  /** Private-message pings quote the message text (off by default: it is a third party's). */
  includeMessageText: boolean;
  /** "Label: detail" of each account check to fix; the account page has the whole checklist. */
  checklistToFix: string[];
  /** App id → ISO end of its refund window, for games bought in the last 14 days. */
  refundableUntil: Record<string, string>;
}

/** Each field stays null until Steam has sent it this run. */
export interface AccountHealth {
  walletCents: number | null;
  walletCurrency: string | null;
  vacBannedApps: number[] | null;
  isLimited: boolean | null;
  /** Family View (parental controls) is on. */
  familyView: boolean | null;
}

export interface CardDropGame {
  appId: number;
  dropsRemaining: number;
}

export const TOKEN_STATES = ["missing", "ok", "expiring", "expired"] as const;

export type TokenState = (typeof TOKEN_STATES)[number];

/** Request body: JSON.stringify leaves out the fields set to undefined. */
export interface AccountInput {
  appId?: number;
  extraAppIds?: number[];
  gameName?: string | undefined;
  autoStart?: boolean;
  humanizeHours?: number;
  profile?: BehaviorProfile;
  onlineStatus?: OnlineStatus;
  richPresence?: Record<string, string>;
  goalHours?: number;
  /** Replaces the whole per-app goal map; app id → hours, 0 removes the goal. */
  goalHoursByApp?: Record<string, number>;
  /** Profile "playing" text, max 64 chars; "" turns it off. */
  customGameTitle?: string;
  farmCards?: boolean;
  includeMessageText?: boolean;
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
  /** Requested but already in the account's library, so never asked for. */
  alreadyOwned?: number[] | null;
  /** DLC skipped because the account does not own its base game: Steam would refuse them. */
  needsBaseGame?: number[] | null;
}

/** One account's claim, or why it could not claim. */
export interface AccountClaimResult {
  username: string;
  result: FreeLicenseResult;
}

/** A claim on every account, running or stopped: one result each, a failure carrying its reason. */
export interface ClaimAllResult {
  accounts: AccountClaimResult[];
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
  /** The game a DLC needs: Steam refuses the DLC to an account without it. Null for a game. */
  baseAppId?: number | null;
  baseName?: string | null;
}

export interface FreeGamesResponse {
  games: FreeGame[];
  lastRefresh: string | null;
  /** Claim the free games on every account, running or stopped, unattended. */
  autoClaim: boolean;
  /** Account → the listed games already in its library (a stopped one from its last read); absent when never read (unknown). */
  owned?: Record<string, number[]>;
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

/** One daily backup kept on the server; mirrors BackupFile in backend/Backups/ScheduledBackups.cs. */
export interface ScheduledBackup {
  name: string;
  createdAt: string;
  bytes: number;
}

export interface ScheduledBackups {
  directory: string;
  kept: number;
  /** Newest first. */
  backups: ScheduledBackup[];
}

/** Mirrors WebhookKind in backend/Notifications/WebhookKind.cs. */
export const INTEGRATION_KINDS = [
  "discord",
  "slack",
  "teams",
  "telegram",
  "ntfy",
  "gotify",
  "pushover",
  "generic",
  "heartbeat",
] as const;

export type IntegrationKind = (typeof INTEGRATION_KINDS)[number];

/** How the last post to an integration went; `error` is a short reason, never a secret. */
export interface DeliveryStatus {
  ok: boolean;
  /** ISO date. */
  at: string;
  error: string | null;
}

/** An integration as the backend shows it: never a URL or token, only a hint. */
export interface Webhook {
  id: string;
  kind: IntegrationKind;
  name: string;
  /** "discord.com/…/1234", "chat 42": enough to tell integrations apart, no secret. */
  hint: string;
  enabled: boolean;
  /** ISO date. */
  createdAt: string;
  /** Null until the first post since the backend started. */
  lastDelivery: DeliveryStatus | null;
  /** Only in the answer that creates a signed generic webhook: shown once. */
  signingSecret?: string;
}

/** The settings an integration is created with; each kind sends only its own fields. */
export interface NewIntegration {
  kind: IntegrationKind;
  name: string;
  url?: string;
  token?: string;
  chatId?: string;
  topic?: string;
  userKey?: string;
  signed?: boolean;
}

/** A change to an integration; a missing setting keeps the stored one. */
export interface IntegrationUpdate {
  name?: string;
  enabled?: boolean;
}

/** Mirrors the levels of backend/Notifications/NotificationFeed.cs. */
const NOTIFICATION_LEVELS = ["success", "info", "warning", "error"] as const;

export type NotificationLevel = (typeof NOTIFICATION_LEVELS)[number];

/** A copy of a Discord notification, shown under the header bell. */
export interface AppNotification {
  id: number;
  /** ISO date. */
  at: string;
  /** The account it is about; null for app-wide events (free games, start/stop). */
  username: string | null;
  title: string;
  detail: string;
  level: NotificationLevel;
  /** The account page tab it opens, e.g. "health"; read with sectionFromQuery. */
  section: string;
}

export interface NotificationPage {
  /** Newest first. */
  items: AppNotification[];
  unread: number;
}

export const isBehaviorProfile: Guard<BehaviorProfile> = oneOf(BEHAVIOR_PROFILES);

export const isOnlineStatus: Guard<OnlineStatus> = oneOf(ONLINE_STATUSES);

const QR_IMAGE_PREFIX = "data:image/png;base64,";

/** Only an inline PNG reaches an <img src>: never a remote or script URL. */
function isQrImage(value: unknown): value is string {
  return isString(value) && value.startsWith(QR_IMAGE_PREFIX);
}

const isLinkStart = objectOf<LinkStart>({
  id: isString,
  qrImage: isQrImage,
  expiresAt: isString,
});

const isLinkProgress = objectOf<LinkProgress>({
  status: oneOf(LINK_STATUSES),
  qrImage: nullable(isQrImage),
  username: nullable(isString),
  error: nullable(isString),
});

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
  autoStart: isBoolean,
  humanizeHours: isNumber,
  profile: isBehaviorProfile,
  onlineStatus: isOnlineStatus,
  richPresence: nullable(recordOf(isString)),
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
      familyView: nullable(isBoolean),
    }),
  ),
  farmCards: isBoolean,
  cardDrops: nullable(
    arrayOf(objectOf<CardDropGame>({ appId: isNumber, dropsRemaining: isNumber })),
  ),
  includeMessageText: isBoolean,
  checklistToFix: arrayOf(isString),
  refundableUntil: recordOf(isString),
});

/**
 * An account as a visitor gets it (backend/Api/VisitorViews.cs): an
 * allowlist without token, wallet, health, error text or settings.
 */
export type VisitorAccount = Pick<
  Account,
  | "username"
  | "personaName"
  | "personaState"
  | "status"
  | "appId"
  | "extraAppIds"
  | "gameName"
  | "emulatedMinutes"
  | "steamPlaytimeMinutes"
  | "emulatedByGame"
  | "daily"
  | "achievements"
  | "cardDrops"
>;

const isVisitorAccountList = arrayOf(
  objectOf<VisitorAccount>({
    username: isString,
    personaName: nullable(isString),
    personaState: nullable(isString),
    status: oneOf(ACCOUNT_STATUSES),
    appId: isNumber,
    extraAppIds: arrayOf(isNumber),
    gameName: nullable(isString),
    emulatedMinutes: isNumber,
    steamPlaytimeMinutes: nullable(isNumber),
    emulatedByGame: arrayOf(
      objectOf<GamePlaytime>({ appId: isNumber, minutes: isNumber, name: nullable(isString) }),
    ),
    daily: arrayOf(objectOf<DailyPlaytime>({ date: isString, minutes: isNumber })),
    achievements: nullable(
      objectOf<AchievementProgress>({
        unlocked: isNumber,
        total: isNumber,
        pinned: nullable(isAchievement),
      }),
    ),
    cardDrops: nullable(
      arrayOf(objectOf<CardDropGame>({ appId: isNumber, dropsRemaining: isNumber })),
    ),
  }),
);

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
  alreadyOwned: optional(nullable(arrayOf(isNumber))),
  needsBaseGame: optional(nullable(arrayOf(isNumber))),
});

const isClaimAllResult = objectOf<ClaimAllResult>({
  accounts: arrayOf(
    objectOf<AccountClaimResult>({ username: isString, result: isFreeLicenseResult }),
  ),
});

const isFreeGamesResponse = objectOf<FreeGamesResponse>({
  games: arrayOf(
    objectOf<FreeGame>({
      appId: isNumber,
      name: isString,
      permanentlyFree: isBoolean,
      firstSeen: isString,
      packageId: optional(nullable(isNumber)),
      baseAppId: optional(nullable(isNumber)),
      baseName: optional(nullable(isString)),
    }),
  ),
  lastRefresh: nullable(isString),
  autoClaim: isBoolean,
  owned: optional(recordOf(arrayOf(isNumber))),
});

const isRestoreResult = objectOf<RestoreResult>({ restored: isNumber });

const isScheduledBackups = objectOf<ScheduledBackups>({
  directory: isString,
  kept: isNumber,
  backups: arrayOf(
    objectOf<ScheduledBackup>({ name: isString, createdAt: isString, bytes: isNumber }),
  ),
});

const isWebhook = objectOf<Webhook>({
  id: isString,
  kind: oneOf(INTEGRATION_KINDS),
  name: isString,
  hint: isString,
  enabled: isBoolean,
  createdAt: isString,
  lastDelivery: nullable(
    objectOf<DeliveryStatus>({ ok: isBoolean, at: isString, error: nullable(isString) }),
  ),
  signingSecret: optional(isString),
});

const isNotificationPage = objectOf<NotificationPage>({
  items: arrayOf(
    objectOf<AppNotification>({
      id: isNumber,
      at: isString,
      username: nullable(isString),
      title: isString,
      detail: isString,
      level: oneOf(NOTIFICATION_LEVELS),
      section: isString,
    }),
  ),
  unread: isNumber,
});

const WEBHOOK_BASE = "/api/settings/webhooks";

const BASE = "/api/accounts";
const LINK_BASE = "/api/links";
const SETUP_BASE = "/api/setup";

/** A backend answer outside 2xx; `backendMessage` is its own `{"error"}` text when it sent one. */
export class ApiError extends Error {
  readonly status: number;
  readonly backendMessage: string | null;

  constructor(status: number, statusText: string, backendMessage: string | null) {
    super(backendMessage ?? `${status} ${statusText}`);
    this.status = status;
    this.backendMessage = backendMessage;
  }
}

function errorMessageOf(body: unknown): string | null {
  return isRecord(body) && isString(body["error"]) && body["error"] !== "" ? body["error"] : null;
}

export async function ensureOk(response: Response): Promise<Response> {
  if (response.status === 401 && typeof window !== "undefined") {
    // Missing, expired or revoked session: clear the cookie so the login page is reachable
    // (proxy.ts redirects cookie-holders away from /login), then go there.
    await fetch("/auth/logout", { method: "POST" }).catch(() => undefined);
    // Full page load on purpose: every piece of client state goes once the session is gone.
    window.location.replace(new URL("/login", window.location.origin));
    throw new Error("Signed out: the session ended");
  }
  if (!response.ok) {
    // A non-JSON error page keeps the status line as the message.
    const body: unknown = await response.json().catch(() => null);
    throw new ApiError(response.status, response.statusText, errorMessageOf(body));
  }
  return response;
}

export async function readJson<T>(response: Response, guard: Guard<T>): Promise<T> {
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

/** Starts a QR sign-in: null adds a new account, a username re-links that one. */
export async function startLink(username: string | null): Promise<LinkStart> {
  const response = await ensureOk(
    await fetch(LINK_BASE, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ username }),
    }),
  );
  return readJson(response, isLinkStart);
}

export async function getLink(id: string): Promise<LinkProgress> {
  const response = await ensureOk(
    await fetch(`${LINK_BASE}/${encodeURIComponent(id)}`, { cache: "no-store" }),
  );
  return readJson(response, isLinkProgress);
}

export async function cancelLink(id: string): Promise<void> {
  await ensureOk(await fetch(`${LINK_BASE}/${encodeURIComponent(id)}`, { method: "DELETE" }));
}

export async function updateAccount(username: string, input: AccountInput): Promise<void> {
  await ensureOk(
    await fetch(`${BASE}/${encodeURIComponent(username)}`, {
      method: "PUT",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(input),
    }),
  );
}

export async function deleteAccount(username: string): Promise<void> {
  await ensureOk(
    await fetch(`${BASE}/${encodeURIComponent(username)}`, {
      method: "DELETE",
    }),
  );
}

export async function startAccount(username: string): Promise<void> {
  await ensureOk(
    await fetch(`${BASE}/${encodeURIComponent(username)}/start`, {
      method: "POST",
    }),
  );
}

export async function stopAccount(username: string): Promise<void> {
  await ensureOk(
    await fetch(`${BASE}/${encodeURIComponent(username)}/stop`, {
      method: "POST",
    }),
  );
}

const isStarting: Guard<{ starting: string[] }> = objectOf({ starting: arrayOf(isString) });

/** Starts every stopped account that has a game, spaced out like at start-up; returns their names. */
export async function startAllAccounts(): Promise<string[]> {
  const response = await ensureOk(await fetch(`${BASE}/start-all`, { method: "POST" }));
  return (await readJson(response, isStarting)).starting;
}

export async function stopAllAccounts(): Promise<void> {
  await ensureOk(await fetch(`${BASE}/stop-all`, { method: "POST" }));
}

export async function pauseAccount(username: string): Promise<void> {
  await ensureOk(
    await fetch(`${BASE}/${encodeURIComponent(username)}/pause`, {
      method: "POST",
    }),
  );
}

export async function listAchievements(username: string): Promise<AchievementList> {
  const response = await ensureOk(
    await fetch(`${BASE}/${encodeURIComponent(username)}/achievements`, {
      cache: "no-store",
    }),
  );
  return readJson(response, isAchievementList);
}

/** Pass null to unpin. */
export async function pinAchievement(username: string, apiName: string | null): Promise<void> {
  await ensureOk(
    await fetch(`${BASE}/${encodeURIComponent(username)}/pin`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ apiName }),
    }),
  );
}

export async function resumeAccount(username: string): Promise<void> {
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

/** Runs a sweep now instead of waiting for the next cycle (takes ~1 min). */
export async function refreshFreeGames(): Promise<FreeGamesResponse> {
  const response = await ensureOk(await fetch("/api/free-games/refresh", { method: "POST" }));
  return readJson(response, isFreeGamesResponse);
}

/**
 * Turns unattended claiming on or off. Once on, every sweep claims the free
 * games on all running accounts and, when a new one shows up, on the stopped
 * ones too; each account also claims them when it starts.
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

/** Claims the listed free games on every account, running or stopped, one after another. */
export async function claimFreeGamesOnAllAccounts(): Promise<ClaimAllResult> {
  const response = await ensureOk(
    await fetch("/api/free-games/claim", {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: "{}",
    }),
  );
  return readJson(response, isClaimAllResult);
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

/** The daily backups kept on the server, newest first. */
export async function getScheduledBackups(): Promise<ScheduledBackups> {
  const response = await ensureOk(await fetch("/api/backup/scheduled", { cache: "no-store" }));
  return readJson(response, isScheduledBackups);
}

export async function listWebhooks(): Promise<Webhook[]> {
  const response = await ensureOk(await fetch(WEBHOOK_BASE, { cache: "no-store" }));
  return readJson(response, arrayOf(isWebhook));
}

/** Adds an integration; the backend answers 400 for a bad name or setting and 409 past 10. */
export async function addWebhook(integration: NewIntegration): Promise<Webhook> {
  const response = await ensureOk(
    await fetch(WEBHOOK_BASE, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(integration),
    }),
  );
  return readJson(response, isWebhook);
}

/** Renames, enables or disables an integration. */
export async function updateWebhook(id: string, update: IntegrationUpdate): Promise<Webhook> {
  const response = await ensureOk(
    await fetch(`${WEBHOOK_BASE}/${encodeURIComponent(id)}`, {
      method: "PUT",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(update),
    }),
  );
  return readJson(response, isWebhook);
}

export async function deleteWebhook(id: string): Promise<void> {
  await ensureOk(await fetch(`${WEBHOOK_BASE}/${encodeURIComponent(id)}`, { method: "DELETE" }));
}

/** Sends a test message to this integration only; 502 when its service refuses it. */
export async function testWebhook(id: string): Promise<void> {
  await ensureOk(await fetch(`${WEBHOOK_BASE}/${encodeURIComponent(id)}/test`, { method: "POST" }));
}

export async function listNotifications(): Promise<NotificationPage> {
  const response = await ensureOk(await fetch("/api/notifications", { cache: "no-store" }));
  return readJson(response, isNotificationPage);
}

const isSetupState = objectOf<SetupState>({
  disclaimerAcceptedAt: nullable(isString),
  completedAt: nullable(isString),
});

export async function getSetup(): Promise<SetupState> {
  const response = await ensureOk(await fetch(SETUP_BASE, { cache: "no-store" }));
  return readJson(response, isSetupState);
}

/** Accepts the disclaimer; on an instance that already has accounts this also closes the setup. */
export async function acceptDisclaimer(): Promise<SetupState> {
  const response = await ensureOk(await fetch(`${SETUP_BASE}/disclaimer`, { method: "POST" }));
  return readJson(response, isSetupState);
}

/** Closes the setup; the backend answers 409 until the disclaimer is accepted. */
export async function completeSetup(): Promise<SetupState> {
  const response = await ensureOk(await fetch(`${SETUP_BASE}/complete`, { method: "POST" }));
  return readJson(response, isSetupState);
}

/** Marks read up to the newest notification shown, so one that arrived since stays unread. */
export async function markNotificationsRead(upTo: number): Promise<void> {
  await ensureOk(
    await fetch("/api/notifications/read", {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ upTo }),
    }),
  );
}

/** The visitor's linked accounts: the same route as listAccounts, answered with the visitor view. */
export async function listVisitorAccounts(): Promise<VisitorAccount[]> {
  const response = await ensureOk(await fetch(BASE, { cache: "no-store" }));
  return readJson(response, isVisitorAccountList);
}

const USERS_BASE = "/api/users";

const isBootstrapState = objectOf<{ needed: boolean }>({ needed: isBoolean });

/** True while no user exists: the wizard then opens on the create-the-admin step. Needs no session. */
export async function isBootstrapNeeded(): Promise<boolean> {
  const response = await ensureOk(await fetch(`${USERS_BASE}/bootstrap`, { cache: "no-store" }));
  return (await readJson(response, isBootstrapState)).needed;
}

export async function getMe(): Promise<Me> {
  const response = await ensureOk(await fetch("/api/auth/me", { cache: "no-store" }));
  return readJson(response, isMe);
}

/** Keeps this session and signs out every other one of the user. */
export async function changePassword(currentPassword: string, newPassword: string): Promise<void> {
  await ensureOk(
    await fetch("/api/auth/password", {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ currentPassword, newPassword }),
    }),
  );
}

export async function listUsers(): Promise<User[]> {
  const response = await ensureOk(await fetch(USERS_BASE, { cache: "no-store" }));
  return readJson(response, isUserList);
}

/** The backend picks the temporary password and returns it this once. */
export async function createUser(
  username: string,
  role: Role,
  accounts: readonly string[],
): Promise<TemporaryPassword> {
  const response = await ensureOk(
    await fetch(USERS_BASE, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ username, role, accounts }),
    }),
  );
  return readJson(response, isTemporaryPassword);
}

/** A role change signs the user out everywhere. */
export async function updateUser(
  id: string,
  role: Role,
  accounts: readonly string[],
): Promise<User> {
  const response = await ensureOk(
    await fetch(`${USERS_BASE}/${encodeURIComponent(id)}`, {
      method: "PUT",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ role, accounts }),
    }),
  );
  return readJson(response, isUser);
}

export async function resetUserPassword(id: string): Promise<TemporaryPassword> {
  const response = await ensureOk(
    await fetch(`${USERS_BASE}/${encodeURIComponent(id)}/reset-password`, { method: "POST" }),
  );
  return readJson(response, isTemporaryPassword);
}

export async function deleteUser(id: string): Promise<void> {
  await ensureOk(await fetch(`${USERS_BASE}/${encodeURIComponent(id)}`, { method: "DELETE" }));
}
