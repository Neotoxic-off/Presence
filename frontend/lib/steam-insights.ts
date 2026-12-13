// What the live Steam session tells about one account: security, points, inventory, family.
// Mirrors backend/Api/InsightsEndpoints.cs and backend/Steam/Insights/*.cs.

import { ApiError, ensureOk, readJson } from "@/lib/api";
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

const STEAM_GUARD_STATES = ["mobile", "email", "none", "unknown"] as const;

export type SteamGuardState = (typeof STEAM_GUARD_STATES)[number];

const FAMILY_ROLES = ["adult", "child", "member"] as const;

export type FamilyRole = (typeof FAMILY_ROLES)[number];

/** One device signed in to Steam with a refresh token of this account. */
export interface SignInSession {
  id: string;
  deviceName: string;
  platform: string;
  /** ISO date, null when Steam never reported one. */
  lastSeen: string | null;
  location: string | null;
  /** The session Presence itself runs on: it cannot be revoked from here. */
  isPresence: boolean;
}

export interface SecurityReport {
  steamGuard: SteamGuardState;
  sessions: SignInSession[];
}

export interface FreePointsItem {
  defid: number;
  name: string;
  type: string;
  imageUrl: string | null;
}

export interface PointsReport {
  balance: number;
  freeItems: FreePointsItem[];
}

export interface PointsClaimResult {
  claimed: string[];
  message: string;
}

/** Market value of the priced part of the inventory. */
export interface InventoryValue {
  amountCents: number;
  currency: string;
  pricedItems: number;
  totalItems: number;
}

export interface InventoryReport {
  cards: number;
  foilCards: number;
  boosterPacks: number;
  gems: number;
  backgrounds: number;
  emoticons: number;
  estimatedValue: InventoryValue | null;
  /** ISO date of the inventory read. */
  fetchedAt: string;
}

export interface FamilyMember {
  steamId: string;
  name: string | null;
  role: FamilyRole;
}

/** An idled app this account borrows from a family member instead of owning it. */
export interface BorrowedApp {
  appId: number;
  ownerSteamId: string;
}

export interface FamilyReport {
  inFamily: boolean;
  name: string | null;
  members: FamilyMember[];
  sharedAppCount: number;
  borrowedIdledApps: BorrowedApp[];
}

/** Only an https image reaches an <img src>: never a script or plain-http URL. */
function isHttpsUrl(value: unknown): value is string {
  return isString(value) && value.startsWith("https://");
}

/** Intl.NumberFormat throws on a malformed currency code, so only ISO 4217 shapes get through. */
function isCurrencyCode(value: unknown): value is string {
  return isString(value) && /^[A-Z]{3}$/.test(value);
}

const isSecurityReport: Guard<SecurityReport> = objectOf<SecurityReport>({
  steamGuard: oneOf(STEAM_GUARD_STATES),
  sessions: arrayOf(
    objectOf<SignInSession>({
      id: isString,
      deviceName: isString,
      platform: isString,
      lastSeen: nullable(isString),
      location: nullable(isString),
      isPresence: isBoolean,
    }),
  ),
});

const isPointsReport: Guard<PointsReport> = objectOf<PointsReport>({
  balance: isNumber,
  freeItems: arrayOf(
    objectOf<FreePointsItem>({
      defid: isNumber,
      name: isString,
      type: isString,
      imageUrl: nullable(isHttpsUrl),
    }),
  ),
});

const isPointsClaimResult: Guard<PointsClaimResult> = objectOf<PointsClaimResult>({
  claimed: arrayOf(isString),
  message: isString,
});

const isInventoryReport: Guard<InventoryReport> = objectOf<InventoryReport>({
  cards: isNumber,
  foilCards: isNumber,
  boosterPacks: isNumber,
  gems: isNumber,
  backgrounds: isNumber,
  emoticons: isNumber,
  estimatedValue: nullable(
    objectOf<InventoryValue>({
      amountCents: isNumber,
      currency: isCurrencyCode,
      pricedItems: isNumber,
      totalItems: isNumber,
    }),
  ),
  fetchedAt: isString,
});

const isFamilyReport: Guard<FamilyReport> = objectOf<FamilyReport>({
  inFamily: isBoolean,
  name: nullable(isString),
  members: arrayOf(
    objectOf<FamilyMember>({
      steamId: isString,
      name: nullable(isString),
      role: oneOf(FAMILY_ROLES),
    }),
  ),
  sharedAppCount: isNumber,
  borrowedIdledApps: arrayOf(objectOf<BorrowedApp>({ appId: isNumber, ownerSteamId: isString })),
});

function insightUrl(username: string, path: string): string {
  return `/api/accounts/${encodeURIComponent(username)}/${path}`;
}

export async function getInsight<T>(username: string, path: string, guard: Guard<T>): Promise<T> {
  const response = await ensureOk(await fetch(insightUrl(username, path), { cache: "no-store" }));
  return readJson(response, guard);
}

export function getSecurity(username: string): Promise<SecurityReport> {
  return getInsight(username, "security", isSecurityReport);
}

/** Signs one device out of Steam. Presence's own session is refused by the backend. */
export async function revokeSession(username: string, sessionId: string): Promise<void> {
  await ensureOk(
    await fetch(insightUrl(username, `security/sessions/${encodeURIComponent(sessionId)}/revoke`), {
      method: "POST",
    }),
  );
}

export function getPoints(username: string): Promise<PointsReport> {
  return getInsight(username, "points", isPointsReport);
}

export async function claimPointsItems(username: string): Promise<PointsClaimResult> {
  const response = await ensureOk(
    await fetch(insightUrl(username, "points/claim"), { method: "POST" }),
  );
  return readJson(response, isPointsClaimResult);
}

export function getInventory(username: string): Promise<InventoryReport> {
  return getInsight(username, "inventory", isInventoryReport);
}

export function getFamily(username: string): Promise<FamilyReport> {
  return getInsight(username, "family", isFamilyReport);
}

/** Why an insight call failed: a stopped account is a normal state, not an error. */
export type InsightFailure =
  { readonly kind: "not-running" } | { readonly kind: "failed"; readonly message: string };

export function insightFailureOf(error: unknown): InsightFailure {
  if (!(error instanceof ApiError)) {
    return { kind: "failed", message: error instanceof Error ? error.message : "Request failed" };
  }
  if (error.status === 409) {
    return { kind: "not-running" };
  }
  if (error.status === 404 && error.backendMessage === null) {
    return { kind: "failed", message: "This account no longer exists" };
  }
  return { kind: "failed", message: error.message };
}

/** Says how partial the estimate is while the market prices are still loading; null when complete. */
export function estimateNote(value: InventoryValue): string | null {
  return value.pricedItems < value.totalItems
    ? `Estimate from ${value.pricedItems} of ${value.totalItems} items, more prices load on the next refresh`
    : null;
}
