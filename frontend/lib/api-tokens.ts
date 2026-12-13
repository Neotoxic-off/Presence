// API tokens for scripts, managed from Settings. Mirrors backend/Api/ApiTokenEndpoints.cs.

import { ensureOk, readJson } from "@/lib/api";
import { arrayOf, type Guard, isString, nullable, objectOf } from "@/lib/json-guards";
import { isRole, ROLES, type Role } from "@/lib/users";

const BASE = "/api/tokens";

/** Lifetimes offered in days; the backend takes 1 to 365 and defaults to 90. */
export const EXPIRY_DAYS = [30, 90, 180, 365] as const;
export const DEFAULT_EXPIRY_DAYS = 90;

/** A token as listed: never its secret, only its last characters. */
export interface ApiToken {
  id: string;
  name: string;
  userId: string;
  username: string;
  role: Role;
  /** ISO dates. */
  createdAt: string;
  expiresAt: string;
  lastUsedAt: string | null;
  tail: string;
}

/** A new token, with the secret the backend shows this once. */
export interface NewApiToken {
  apiToken: ApiToken;
  token: string;
}

const isApiToken = objectOf<ApiToken>({
  id: isString,
  name: isString,
  userId: isString,
  username: isString,
  role: isRole,
  createdAt: isString,
  expiresAt: isString,
  lastUsedAt: nullable(isString),
  tail: isString,
});

const isApiTokenList: Guard<ApiToken[]> = arrayOf(isApiToken);

const isNewApiToken = objectOf<NewApiToken>({ apiToken: isApiToken, token: isString });

/** Own tokens; an admin gets everyone's. */
export async function listApiTokens(): Promise<ApiToken[]> {
  const response = await ensureOk(await fetch(BASE, { cache: "no-store" }));
  return readJson(response, isApiTokenList);
}

export async function createApiToken(
  name: string,
  role: Role,
  expiresInDays: number,
): Promise<NewApiToken> {
  const response = await ensureOk(
    await fetch(BASE, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ name, role, expiresInDays }),
    }),
  );
  return readJson(response, isNewApiToken);
}

export async function revokeApiToken(id: string): Promise<void> {
  await ensureOk(await fetch(`${BASE}/${encodeURIComponent(id)}`, { method: "DELETE" }));
}

/** The roles a token of `role`'s holder may get: Operator up to their own, never Visitor. */
export function tokenRoles(role: Role | undefined): Role[] {
  const own = role === undefined ? 0 : ROLES.indexOf(role);
  return ROLES.filter((candidate, index) => candidate !== "Visitor" && index <= own);
}
