// Checking and managing one account: its checklist, QR link history, Steam profile and
// the in-game hours each behavior profile gives.
// Mirrors backend/Api/AccountToolsEndpoints.cs and backend/Steam/Insights/AccountChecklist.cs.

import { ensureOk, readJson, type Account, type BehaviorProfile } from "@/lib/api";
import { formatRelativeTime } from "@/lib/format";
import {
  arrayOf,
  type Guard,
  isNumber,
  isString,
  nullable,
  objectOf,
  oneOf,
} from "@/lib/json-guards";

const CHECK_STATUSES = ["ok", "fix", "unknown"] as const;
export type CheckStatus = (typeof CHECK_STATUSES)[number];

const CREDENTIAL_KINDS = ["password", "email", "reset"] as const;
export type CredentialKind = (typeof CREDENTIAL_KINDS)[number];

const LINK_KINDS = ["linked", "relinked"] as const;
export type LinkKind = (typeof LINK_KINDS)[number];

const PRIVACY_LEVELS = ["public", "friends", "private", "unknown"] as const;
export type PrivacyLevel = (typeof PRIVACY_LEVELS)[number];

/** One check of the account, with how to fix it and Steam's page about it. */
export interface ChecklistItem {
  id: string;
  label: string;
  status: CheckStatus;
  detail: string;
  fix: string;
  helpUrl: string;
}

/** A sign-in detail Steam saw change, at a Unix time in seconds. */
export interface CredentialChange {
  kind: CredentialKind;
  at: number;
}

export interface Checklist {
  items: ChecklistItem[];
  steamLevel: number | null;
  /** Newest first. */
  credentialChanges: CredentialChange[];
}

/** One QR link of the account; times in Unix seconds. */
export interface LinkEvent {
  kind: LinkKind;
  at: number;
  tokenExpiresAt: number | null;
}

export interface ProfilePrivacy {
  profile: PrivacyLevel;
  inventory: PrivacyLevel;
  gifts: PrivacyLevel;
  ownedGames: PrivacyLevel;
  playtime: PrivacyLevel;
  friends: PrivacyLevel;
}

export interface Profile {
  personaName: string | null;
  /** Null when Steam did not answer. */
  privacy: ProfilePrivacy | null;
}

/** In-game hours of one day ("2026-12-13") in the viewer's time zone under each behavior profile. */
export interface ScheduleDay {
  date: string;
  hours: Record<BehaviorProfile, number>;
}

/** Steam's own page for what Presence cannot change: avatar uploads. */
export const STEAM_AVATAR_URL = "https://steamcommunity.com/my/edit/avatar";

/** Mirrors AccountProfile.MaxNameLength on the backend, which has the last word. */
export const PERSONA_NAME_MAX_LENGTH = 32;

const isChecklist: Guard<Checklist> = objectOf<Checklist>({
  items: arrayOf(
    objectOf<ChecklistItem>({
      id: isString,
      label: isString,
      status: oneOf(CHECK_STATUSES),
      detail: isString,
      fix: isString,
      // Only an https link reaches an <a href>.
      helpUrl: (value): value is string => isString(value) && value.startsWith("https://"),
    }),
  ),
  steamLevel: nullable(isNumber),
  credentialChanges: arrayOf(
    objectOf<CredentialChange>({ kind: oneOf(CREDENTIAL_KINDS), at: isNumber }),
  ),
});

const isLinkHistory: Guard<LinkEvent[]> = arrayOf(
  objectOf<LinkEvent>({
    kind: oneOf(LINK_KINDS),
    at: isNumber,
    tokenExpiresAt: nullable(isNumber),
  }),
);

const isPrivacyLevel = oneOf(PRIVACY_LEVELS);

const isProfile: Guard<Profile> = objectOf<Profile>({
  personaName: nullable(isString),
  privacy: nullable(
    objectOf<ProfilePrivacy>({
      profile: isPrivacyLevel,
      inventory: isPrivacyLevel,
      gifts: isPrivacyLevel,
      ownedGames: isPrivacyLevel,
      playtime: isPrivacyLevel,
      friends: isPrivacyLevel,
    }),
  ),
});

const isSchedulePreview: Guard<ScheduleDay[]> = arrayOf(
  objectOf<ScheduleDay>({
    date: isString,
    hours: objectOf<Record<BehaviorProfile, number>>({
      Custom: isNumber,
      Human: isNumber,
      Nerd: isNumber,
      Shared: isNumber,
    }),
  }),
);

function accountUrl(username: string, path: string): string {
  return `/api/accounts/${encodeURIComponent(username)}/${path}`;
}

async function getJson<T>(username: string, path: string, guard: Guard<T>): Promise<T> {
  const response = await ensureOk(await fetch(accountUrl(username, path), { cache: "no-store" }));
  return readJson(response, guard);
}

export function getChecklist(username: string): Promise<Checklist> {
  return getJson(username, "checklist", isChecklist);
}

export function getLinkHistory(username: string): Promise<LinkEvent[]> {
  return getJson(username, "links", isLinkHistory);
}

export function getProfile(username: string): Promise<Profile> {
  return getJson(username, "profile", isProfile);
}

/** The next 7 days in the browser's time zone, today first. */
export function getSchedulePreview(username: string): Promise<ScheduleDay[]> {
  const timeZone = encodeURIComponent(Intl.DateTimeFormat().resolvedOptions().timeZone);
  return getJson(username, `schedule-preview?timeZone=${timeZone}`, isSchedulePreview);
}

/** "Human · ~5 h/day" from the week's mean; the bare label while the week is unknown. */
export function profileOptionLabel(
  label: string,
  days: readonly ScheduleDay[],
  profile: BehaviorProfile,
): string {
  if (days.length === 0) return label;
  const mean = days.reduce((sum, day) => sum + day.hours[profile], 0) / days.length;
  return `${label} · ~${String(Math.round(mean))} h/day`;
}

/** "Mon" for "2026-12-14": a calendar date, so it is parsed and named at the same offset. */
export function weekdayOf(date: string): string {
  return new Date(`${date}T00:00:00Z`).toLocaleDateString("en-US", {
    weekday: "short",
    timeZone: "UTC",
  });
}

/**
 * When a goal `remainingMinutes` away is reached, from the in-game hours of the
 * next days (today first), then their mean past the last one: "done today",
 * "done tomorrow", "done in ~9 d". Null when those days hold no playtime.
 */
export function goalEta(remainingMinutes: number, hoursPerDay: readonly number[]): string | null {
  const days = daysToGoal(remainingMinutes, hoursPerDay);
  if (days === null) return null;
  if (days === 0) return "done today";
  if (days === 1) return "done tomorrow";
  return `done in ~${String(days)} d`;
}

/** 0 = today. */
function daysToGoal(remainingMinutes: number, hoursPerDay: readonly number[]): number | null {
  let left = remainingMinutes;
  for (const [index, hours] of hoursPerDay.entries()) {
    left -= hours * 60;
    if (left <= 0) return index;
  }
  const meanMinutes =
    (hoursPerDay.reduce((sum, hours) => sum + hours, 0) / hoursPerDay.length) * 60;
  // Also false for an empty week, whose mean is NaN.
  if (!(meanMinutes > 0)) return null;
  return hoursPerDay.length - 1 + Math.ceil(left / meanMinutes);
}

/**
 * The warning on a game still inside Steam's refund window, null outside it:
 * Steam refunds a game played under 2 h, so idling it past that ends the refund.
 */
export function refundNote(until: string | undefined, now: Date): string | null {
  if (until === undefined || new Date(until) <= now) return null;
  const day = new Date(until).toLocaleDateString("en-US", { month: "short", day: "numeric" });
  return `Refundable until ${day} if played under 2 h: idling it past 2 h ends the refund.`;
}

/** Asks Steam to rename the profile; the new name shows once Steam confirms it. */
export async function renamePersona(username: string, name: string): Promise<void> {
  await ensureOk(
    await fetch(accountUrl(username, "profile/name"), {
      method: "PUT",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ name }),
    }),
  );
}

/** Why a profile name would be refused, checked before the round trip; null when it is fine. */
export function personaNameError(name: string, current: string | null): string | null {
  const trimmed = name.trim();
  // Code points, as the backend counts them: an emoji is one character.
  const length = Array.from(trimmed).length;
  if (length === 0) return "Enter a name";
  if (length > PERSONA_NAME_MAX_LENGTH) return `At most ${PERSONA_NAME_MAX_LENGTH} characters`;
  if (/\p{Cc}/u.test(trimmed)) return "No control characters";
  if (trimmed === current) return "That is already the name";
  return null;
}

/** The accounts-table badge: how many checks need a fix, and which; null when none does. */
export function checklistBadge(
  account: Pick<Account, "checklistToFix">,
): { label: string; title: string } | null {
  const toFix = account.checklistToFix;
  if (toFix.length === 0) return null;
  return { label: `${toFix.length} to fix`, title: `Account checks to fix: ${toFix.join(" · ")}` };
}

/** Why the account should be re-linked now, or null while its token is fine. */
export function relinkReason(account: Pick<Account, "tokenState">): string | null {
  switch (account.tokenState) {
    case "ok":
      return null;
    case "expiring":
      return "Its sign-in expires soon";
    case "expired":
      return "Its sign-in expired";
    case "missing":
      return "Steam refused its sign-in, or none is stored";
  }
}

const CREDENTIAL_LABELS: Record<CredentialKind, string> = {
  password: "Password changed",
  email: "Email changed",
  reset: "Password reset",
};

export function credentialChangeLabel(change: CredentialChange): string {
  return CREDENTIAL_LABELS[change.kind];
}

/** How far the checklist is, e.g. "4 of 6 ok · 1 to fix". */
export function checklistSummary(items: readonly ChecklistItem[]): string {
  const ok = items.filter((item) => item.status === "ok").length;
  const toFix = items.filter((item) => item.status === "fix").length;
  if (ok + toFix === 0) return "Not read yet: the checks run when the account logs on";
  const summary = `${ok} of ${items.length} ok`;
  return toFix === 0 ? summary : `${summary} · ${toFix} to fix`;
}

/** A link event as one line, e.g. "Re-linked" or "Linked". */
export function linkEventLabel(event: LinkEvent): string {
  return event.kind === "linked" ? "Linked" : "Re-linked";
}

/** ISO date of a Unix time in seconds, for formatRelativeTime. */
export function isoOf(unixSeconds: number): string {
  return new Date(unixSeconds * 1000).toISOString();
}

/** The sign-in a link gave, as of now: "sign-in expires in 7 mo" or "sign-in expired 6 mo ago". */
export function tokenExpiryText(expiresAt: number, nowMs: number): string {
  const when = formatRelativeTime(isoOf(expiresAt), new Date(nowMs));
  return expiresAt * 1000 > nowMs ? `sign-in expires ${when}` : `sign-in expired ${when}`;
}
