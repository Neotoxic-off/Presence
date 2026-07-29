import { demoAchievements, isDemoAccount } from "@/lib/demo";

export type AccountStatus =
  | "Stopped"
  | "Connecting"
  | "Authenticating"
  | "InGame"
  | "Paused"
  | "PlayingElsewhere"
  | "InUseElsewhere"
  | "Error";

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

export type BehaviorProfile = "Custom" | "Human" | "Nerd" | "Shared";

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
}

export type TokenState = "missing" | "ok" | "expiring" | "expired";

export interface AccountInput {
  username?: string;
  password?: string;
  guardCode?: string;
  appId?: number;
  extraAppIds?: number[];
  gameName?: string;
  autoStart?: boolean;
  humanizeHours?: number;
  profile?: BehaviorProfile;
  richPresence?: Record<string, string>;
  sharedSecret?: string;
  goalHours?: number;
  /** Replaces the whole per-app goal map; app id → hours, 0 removes the goal. */
  goalHoursByApp?: Record<string, number>;
  /** Per-account Discord webhook; "" clears it back to the global one. */
  discordWebhookUrl?: string;
}

export interface FreeLicenseResult {
  ok: boolean;
  granted: number[];
  message: string;
  /**
   * Giveaways that were never sent to Steam: a limited "free to keep" promo is
   * a store-side purchase the client session cannot claim.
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
}

export interface FreeGamesResponse {
  games: FreeGame[];
  lastRefresh: string | null;
  /** Claim every newly-spotted free game on all running accounts, unattended. */
  autoClaim: boolean;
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

const BASE = "/api/accounts";

async function ensureOk(response: Response): Promise<Response> {
  if (response.status === 401 && typeof window !== "undefined") {
    // Stale or missing key: clear the cookie so the login page is reachable
    // (middleware redirects cookie-holders away from /login), then go there.
    await fetch("/auth/logout", { method: "POST" }).catch(() => undefined);
    window.location.href = "/login";
    throw new Error("Signed out: invalid admin key");
  }
  if (!response.ok) {
    let message = `${response.status} ${response.statusText}`;
    try {
      const body = (await response.json()) as { error?: string };
      if (body.error) {
        message = body.error;
      }
    } catch {
      // keep default message
    }
    throw new Error(message);
  }
  return response;
}

export async function listAccounts(): Promise<Account[]> {
  const response = await ensureOk(await fetch(BASE, { cache: "no-store" }));
  return (await response.json()) as Account[];
}

export interface ActivityEvent {
  timestamp: string;
  username: string;
  level: string;
  message: string;
}

export async function listEvents(limit = 50): Promise<ActivityEvent[]> {
  const response = await ensureOk(
    await fetch(`/api/events?limit=${limit}`, { cache: "no-store" }),
  );
  return (await response.json()) as ActivityEvent[];
}

export async function searchApps(query: string): Promise<AppSearchResult[]> {
  const response = await ensureOk(
    await fetch(`/api/apps/search?query=${encodeURIComponent(query)}`, {
      cache: "no-store",
    }),
  );
  return (await response.json()) as AppSearchResult[];
}

export async function browseCatalog(
  query: string,
  page = 0,
  pageSize = 60,
): Promise<CatalogPage> {
  const params = new URLSearchParams({
    query,
    page: String(page),
    pageSize: String(pageSize),
  });
  const response = await ensureOk(
    await fetch(`/api/apps/catalog?${params}`, { cache: "no-store" }),
  );
  return (await response.json()) as CatalogPage;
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

export async function updateAccount(
  username: string,
  input: AccountInput,
): Promise<void> {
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

export async function listAchievements(
  username: string,
): Promise<AchievementList> {
  if (isDemoAccount(username)) {
    return demoAchievements();
  }

  const response = await ensureOk(
    await fetch(`${BASE}/${encodeURIComponent(username)}/achievements`, {
      cache: "no-store",
    }),
  );
  return (await response.json()) as AchievementList;
}

/** Pass null to unpin. */
export async function pinAchievement(
  username: string,
  apiName: string | null,
): Promise<void> {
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
  return (await response.json()) as FreeLicenseResult;
}

export async function listFreeGames(): Promise<FreeGamesResponse> {
  const response = await ensureOk(
    await fetch("/api/free-games", { cache: "no-store" }),
  );
  return (await response.json()) as FreeGamesResponse;
}

/** Runs a sweep now instead of waiting for the next cycle (takes ~1 min). */
export async function refreshFreeGames(): Promise<FreeGamesResponse> {
  const response = await ensureOk(
    await fetch("/api/free-games/refresh", { method: "POST" }),
  );
  return (await response.json()) as FreeGamesResponse;
}

/**
 * Turns unattended claiming on or off. Once on, every sweep that finds a new
 * free game claims it on all running accounts without anyone clicking.
 */
export async function setFreeGamesAutoClaim(
  enabled: boolean,
): Promise<FreeGamesResponse> {
  const response = await ensureOk(
    await fetch("/api/free-games/auto-claim", {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ enabled }),
    }),
  );
  return (await response.json()) as FreeGamesResponse;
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
  return (await response.json()) as FreeLicenseResult;
}

/** Bulk creation from pasted CSV lines and/or maFiles. */
export async function importAccounts(
  text: string,
  autoStart: boolean,
): Promise<ImportResponse> {
  const response = await ensureOk(
    await fetch(`${BASE}/import`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ text, autoStart }),
    }),
  );
  return (await response.json()) as ImportResponse;
}

/** Uploads a backup zip; the backend stops the workers, restores and restarts. */
export async function restoreBackup(file: File): Promise<{ restored: number }> {
  const response = await ensureOk(
    await fetch("/api/restore", {
      method: "POST",
      headers: { "Content-Type": "application/zip" },
      body: file,
    }),
  );
  return (await response.json()) as { restored: number };
}
