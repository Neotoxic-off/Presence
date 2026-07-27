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
  goalHours: number;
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
}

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

export async function pauseAccount(username: string): Promise<void> {
  await ensureOk(
    await fetch(`${BASE}/${encodeURIComponent(username)}/pause`, {
      method: "POST",
    }),
  );
}

export async function listAchievements(
  username: string,
): Promise<AchievementList> {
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
