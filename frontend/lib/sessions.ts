// Where the signed-in user is signed in. Mirrors backend/Api/SessionEndpoints.cs.

import { ensureOk, readJson } from "@/lib/api";
import { arrayOf, type Guard, isBoolean, isString, nullable, objectOf } from "@/lib/json-guards";

const BASE = "/api/auth/sessions";

export interface SignInSession {
  /** Names the session; never its token. */
  id: string;
  /** The browser's User-Agent at sign-in; null when it sent none. */
  device: string | null;
  /** ISO dates. */
  createdAt: string;
  lastSeenAt: string;
  /** The session of this browser. */
  current: boolean;
}

const isSessionList: Guard<SignInSession[]> = arrayOf(
  objectOf<SignInSession>({
    id: isString,
    device: nullable(isString),
    createdAt: isString,
    lastSeenAt: isString,
    current: isBoolean,
  }),
);

/** Most recently used first. */
export async function listSessions(): Promise<SignInSession[]> {
  const response = await ensureOk(await fetch(BASE, { cache: "no-store" }));
  return readJson(response, isSessionList);
}

export async function revokeSession(id: string): Promise<void> {
  await ensureOk(await fetch(`${BASE}/${encodeURIComponent(id)}`, { method: "DELETE" }));
}

/** Signs out every other browser of this user; this one stays signed in. */
export async function revokeOtherSessions(): Promise<void> {
  await ensureOk(await fetch(`${BASE}/revoke-others`, { method: "POST" }));
}

/* First match wins: Edge and Opera also say Chrome, Chrome also says Safari, Android also says Linux. */
const BROWSERS: readonly (readonly [RegExp, string])[] = [
  [/Edg(A|iOS)?\//, "Edge"],
  [/OPR\//, "Opera"],
  [/Firefox\/|FxiOS\//, "Firefox"],
  [/Chrome\/|CriOS\//, "Chrome"],
  [/Safari\//, "Safari"],
];

const SYSTEMS: readonly (readonly [RegExp, string])[] = [
  [/Windows/, "Windows"],
  [/Android/, "Android"],
  [/iPhone|iPad/, "iOS"],
  [/CrOS/, "ChromeOS"],
  [/Mac OS X|Macintosh/, "macOS"],
  [/Linux/, "Linux"],
];

function firstMatch(agent: string, table: readonly (readonly [RegExp, string])[]): string | null {
  return table.find(([pattern]) => pattern.test(agent))?.[1] ?? null;
}

/** "Firefox on Windows" from a User-Agent; "Unknown device" when neither part is known. */
export function deviceLabel(agent: string | null): string {
  const browser = agent === null ? null : firstMatch(agent, BROWSERS);
  const system = agent === null ? null : firstMatch(agent, SYSTEMS);
  if (browser && system) return `${browser} on ${system}`;
  return browser ?? system ?? "Unknown device";
}
