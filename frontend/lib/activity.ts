// Key activation and what waits for each account on Steam.
// Mirrors backend/Api/ActivityEndpoints.cs and backend/Steam/Activity/*.cs.

import { ensureOk, readJson } from "@/lib/api";
import {
  arrayOf,
  type Guard,
  isNumber,
  isString,
  nullable,
  objectOf,
  oneOf,
} from "@/lib/json-guards";

/** Counts only: Steam's notification bodies and senders never reach the UI. */
export interface PendingCounts {
  gifts: number;
  friendInvites: number;
  familyInvites: number;
  tradeOffers: number;
  confirmations: number;
  unread: number;
}

export interface AccountPending {
  username: string;
  pending: PendingCounts;
}

export type PendingKind = keyof PendingCounts;

/** One non-zero count, with the Steam page that handles it (null: no web page). */
export interface PendingEntry {
  kind: PendingKind;
  count: number;
  label: string;
  href: string | null;
}

const KEY_OUTCOMES = [
  "activated",
  "owned",
  "invalid",
  "used",
  "region-locked",
  "rate-limited",
  "failed",
  "skipped",
] as const;

export type KeyOutcome = (typeof KEY_OUTCOMES)[number];

export interface KeyResult {
  /** Masked: only the last five characters are ever sent back. */
  key: string;
  outcome: KeyOutcome;
  items: string[];
  detail: string | null;
}

export interface KeyRedeemReport {
  status: "done";
  results: KeyResult[];
  /** ISO date while the account is paused after too many failed keys. */
  cooldownUntil: string | null;
}

/** Same limits as backend/Steam/Activity/CdKeys.cs. */
export const MAX_KEYS = 10;
export const MAX_KEY_INPUT_LENGTH = 2000;

const KEY_PATTERN =
  /^[0-9A-Z]{4,7}-[0-9A-Z]{4,7}-[0-9A-Z]{4,7}(?:(?:-[0-9A-Z]{4,7})?(?:-[0-9A-Z]{4,7}))?$/i;

// Exactly .NET's char.IsWhiteSpace set plus , and ; (JS \s adds U+FEFF and lacks U+0085).
const KEY_SEPARATORS =
  /[\t\n\v\f\r \u0085\u00a0\u1680\u2000-\u200a\u2028\u2029\u202f\u205f\u3000,;]+/;

const isPendingCounts: Guard<PendingCounts> = objectOf<PendingCounts>({
  gifts: isNumber,
  friendInvites: isNumber,
  familyInvites: isNumber,
  tradeOffers: isNumber,
  confirmations: isNumber,
  unread: isNumber,
});

const isAccountPendingList: Guard<AccountPending[]> = arrayOf(
  objectOf<AccountPending>({ username: isString, pending: isPendingCounts }),
);

const isKeyRedeemReport: Guard<KeyRedeemReport> = objectOf<KeyRedeemReport>({
  status: oneOf(["done"] as const),
  results: arrayOf(
    objectOf<KeyResult>({
      key: isString,
      outcome: oneOf(KEY_OUTCOMES),
      items: arrayOf(isString),
      detail: nullable(isString),
    }),
  ),
  cooldownUntil: nullable(isString),
});

/** Pending counts of every running account that answered. */
export async function listPending(): Promise<AccountPending[]> {
  const response = await ensureOk(await fetch("/api/activity/pending", { cache: "no-store" }));
  return readJson(response, isAccountPendingList);
}

/** Counts by lower-cased username, the way the account rows look them up. */
export function pendingByUsername(list: AccountPending[]): ReadonlyMap<string, PendingCounts> {
  return new Map(list.map((entry) => [entry.username.toLowerCase(), entry.pending]));
}

/** Activates the pasted keys on one account; a 429 carries the end of its cooldown. */
export async function redeemKeys(username: string, keys: string): Promise<KeyRedeemReport> {
  const response = await ensureOk(
    await fetch(`/api/accounts/${encodeURIComponent(username)}/keys`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ keys }),
    }),
  );
  return readJson(response, isKeyRedeemReport);
}

const PENDING_KINDS: readonly {
  kind: PendingKind;
  one: string;
  many: string;
  href: string | null;
}[] = [
  {
    kind: "gifts",
    one: "gift",
    many: "gifts",
    href: "https://steamcommunity.com/my/inventory/#pending_gifts",
  },
  {
    kind: "friendInvites",
    one: "friend invite",
    many: "friend invites",
    href: "https://steamcommunity.com/my/friends/pending",
  },
  {
    kind: "familyInvites",
    one: "family invite",
    many: "family invites",
    href: "https://store.steampowered.com/account/familymanagement",
  },
  {
    kind: "tradeOffers",
    one: "trade offer",
    many: "trade offers",
    href: "https://steamcommunity.com/my/tradeoffers",
  },
  // Mobile confirmations live in the Steam Mobile app only.
  { kind: "confirmations", one: "confirmation", many: "confirmations", href: null },
  { kind: "unread", one: "unread notification", many: "unread notifications", href: null },
];

/** The non-zero counts, actionable ones first. */
export function pendingEntries(counts: PendingCounts): PendingEntry[] {
  return PENDING_KINDS.filter(({ kind }) => counts[kind] > 0).map(({ kind, one, many, href }) => ({
    kind,
    count: counts[kind],
    label: `${counts[kind]} ${counts[kind] === 1 ? one : many}`,
    href,
  }));
}

/** What needs the owner: every count but the unread notifications, which repeat the others. */
export function pendingTotal(counts: PendingCounts): number {
  return pendingEntries(counts)
    .filter((entry) => entry.kind !== "unread")
    .reduce((sum, entry) => sum + entry.count, 0);
}

/** "2 gifts · 1 friend invite", for a tooltip or a screen reader. */
export function pendingSummary(counts: PendingCounts): string {
  return pendingEntries(counts)
    .filter((entry) => entry.kind !== "unread")
    .map((entry) => entry.label)
    .join(" · ");
}

/** What the paste holds before it is sent: the same split and checks as the backend. */
export function previewKeys(text: string): {
  keys: number;
  malformed: number;
  error: string | null;
} {
  const entries = text.split(KEY_SEPARATORS).filter((entry) => entry.length > 0);
  const malformed = entries.filter((entry) => !KEY_PATTERN.test(entry)).length;
  const keys = new Set(
    entries.filter((entry) => KEY_PATTERN.test(entry)).map((entry) => entry.toUpperCase()),
  ).size;

  const error =
    text.length > MAX_KEY_INPUT_LENGTH
      ? `At most ${MAX_KEY_INPUT_LENGTH} characters at a time`
      : malformed > 0
        ? `${malformed} ${malformed === 1 ? "entry is" : "entries are"} not a Steam key`
        : keys > MAX_KEYS
          ? `At most ${MAX_KEYS} keys at a time`
          : null;

  return { keys, malformed, error };
}

const OUTCOME_LABELS: Record<KeyOutcome, string> = {
  activated: "Activated",
  owned: "Already owned",
  invalid: "Invalid key",
  used: "Already used",
  "region-locked": "Region locked",
  "rate-limited": "Rate limited",
  failed: "Failed",
  skipped: "Not sent",
};

export function outcomeLabel(outcome: KeyOutcome): string {
  return OUTCOME_LABELS[outcome];
}

/** Success reads green, a key the owner can do nothing about reads muted, the rest warns. */
export function outcomeTone(outcome: KeyOutcome): "success" | "muted" | "warning" {
  if (outcome === "activated") return "success";
  return outcome === "owned" || outcome === "skipped" ? "muted" : "warning";
}

/** "2 activated · 1 already owned", in the order of the outcomes. */
export function redeemSummary(results: KeyResult[]): string {
  return KEY_OUTCOMES.map((outcome) => ({
    outcome,
    count: results.filter((result) => result.outcome === outcome).length,
  }))
    .filter((entry) => entry.count > 0)
    .map((entry) => `${entry.count} ${outcomeLabel(entry.outcome).toLowerCase()}`)
    .join(" · ");
}

/** Local wall-clock time a cooldown ends, e.g. "14:05". */
export function cooldownTime(iso: string): string {
  return new Date(iso).toLocaleTimeString([], {
    hour: "2-digit",
    minute: "2-digit",
    hour12: false,
  });
}
