// One account's store side: its region, the free DLC of its games and the licences Presence added.
// Mirrors backend/Api/StoreEndpoints.cs, backend/Steam/StoreLedger.cs and backend/Steam/FreeDlcClaimer.cs.

import { ensureOk, type FreeLicenseResult, readJson } from "@/lib/api";
import {
  arrayOf,
  type Guard,
  isBoolean,
  isNumber,
  isString,
  nullable,
  objectOf,
  optional,
  recordOf,
} from "@/lib/json-guards";

/** A licence Presence claimed and saw land in the library: the only kind it offers to remove. */
export interface ClaimedLicense {
  appId: number;
  /** Null when the name was unknown at claim time. */
  name: string | null;
  /** ISO date of the first claim. */
  claimedAt: string;
}

export interface FreeDlcStatus {
  /** Free DLC found and not requested yet. */
  pending: number;
  /** Licence requests the account may still send this hour. */
  budgetLeft: number;
  budgetPerHour: number;
  /** ISO date the next request frees up; null while some are left. */
  resumesAt: string | null;
  /** ISO date of the last DLC lookup; null before the first. */
  scannedAt: string | null;
}

export interface StoreOverview {
  /** Store country code, e.g. "FR"; null until read once from a live session. */
  country: string | null;
  /** A logged-on session: removals can run now. */
  live: boolean;
  /** Newest first. */
  claimed: ClaimedLicense[];
  freeDlc: FreeDlcStatus;
}

export interface RemoveLicensesResult {
  removed: number[];
  /** App id → why Steam did not remove it. */
  failed: Record<string, string>;
  message: string;
}

const isStoreOverview = objectOf<StoreOverview>({
  country: nullable(isString),
  live: isBoolean,
  claimed: arrayOf(
    objectOf<ClaimedLicense>({ appId: isNumber, name: nullable(isString), claimedAt: isString }),
  ),
  freeDlc: objectOf<FreeDlcStatus>({
    pending: isNumber,
    budgetLeft: isNumber,
    budgetPerHour: isNumber,
    resumesAt: nullable(isString),
    scannedAt: nullable(isString),
  }),
});

const isFreeLicenseResult = objectOf<FreeLicenseResult>({
  ok: isBoolean,
  granted: arrayOf(isNumber),
  message: isString,
  storeOnly: optional(nullable(arrayOf(isNumber))),
  alreadyOwned: optional(nullable(arrayOf(isNumber))),
  needsBaseGame: optional(nullable(arrayOf(isNumber))),
});

const isRemoveLicensesResult = objectOf<RemoveLicensesResult>({
  removed: arrayOf(isNumber),
  failed: recordOf(isString),
  message: isString,
});

function accountUrl(username: string, path: string): string {
  return `/api/accounts/${encodeURIComponent(username)}/${path}`;
}

async function post<T>(url: string, body: unknown, guard: Guard<T>): Promise<T> {
  const response = await ensureOk(
    await fetch(url, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(body),
    }),
  );
  return readJson(response, guard);
}

export async function getStoreOverview(username: string): Promise<StoreOverview> {
  const response = await ensureOk(
    await fetch(accountUrl(username, "store"), { cache: "no-store" }),
  );
  return readJson(response, isStoreOverview);
}

/** Claims the free DLC of the account's games, within its hourly licence budget; a stopped account logs on briefly. */
export function claimFreeDlc(username: string): Promise<FreeLicenseResult> {
  return post(accountUrl(username, "free-dlc"), {}, isFreeLicenseResult);
}

/** Removes licences Presence added; the backend refuses any other. */
export function removeClaimedLicenses(
  username: string,
  appIds: readonly number[],
): Promise<RemoveLicensesResult> {
  return post(accountUrl(username, "claimed-licenses/remove"), { appIds }, isRemoveLicensesResult);
}

/** "France (FR)"; the bare code when the runtime does not know it; null when unknown. */
export function countryLabel(code: string | null): string | null {
  if (code === null) {
    return null;
  }
  try {
    const name = new Intl.DisplayNames(["en"], { type: "region" }).of(code);
    return name && name !== code ? `${name} (${code})` : code;
  } catch {
    // Not an ISO region code: show what Steam sent.
    return code;
  }
}

/** One line on where the free DLC stand, e.g. "3 waiting · 37 of 40 licence requests left this hour". */
export function freeDlcLine(status: FreeDlcStatus, now: Date): string {
  const waiting =
    status.scannedAt === null
      ? "Not looked up yet"
      : status.pending > 0
        ? `${String(status.pending)} waiting`
        : "None waiting";
  const budget =
    status.resumesAt !== null && status.budgetLeft === 0
      ? `hourly budget used, resumes in ${minutesUntil(status.resumesAt, now)}`
      : `${String(status.budgetLeft)} of ${String(status.budgetPerHour)} licence requests left this hour`;
  return `${waiting} · ${budget}`;
}

function minutesUntil(iso: string, now: Date): string {
  const minutes = Math.max(1, Math.ceil((Date.parse(iso) - now.getTime()) / 60_000));
  return `${String(minutes)} min`;
}

/** The licence's name, or its app id when the name was never known. */
export function licenseName(license: ClaimedLicense): string {
  return license.name ?? `App ${String(license.appId)}`;
}

/** Adds the app to the selection, or takes it out when it is in. */
export function toggled(selected: readonly number[], appId: number): number[] {
  return selected.includes(appId) ? selected.filter((id) => id !== appId) : [...selected, appId];
}

/** The claimed licences still listed after a removal. */
export function afterRemoval(
  claimed: readonly ClaimedLicense[],
  result: RemoveLicensesResult,
): ClaimedLicense[] {
  return claimed.filter((license) => !result.removed.includes(license.appId));
}
