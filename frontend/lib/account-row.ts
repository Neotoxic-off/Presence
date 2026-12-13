import type { Account, AccountStatus, TokenState } from "@/lib/api";
import { dropsLeft } from "@/lib/account-summary";
import { formatRelativeTime } from "@/lib/format";

const STATUS_TEXT: Record<AccountStatus, string> = {
  InGame: "In-game",
  Connecting: "Connecting",
  Authenticating: "Authenticating",
  Paused: "Paused · human break",
  PlayingElsewhere: "Playing elsewhere",
  InUseElsewhere: "In use",
  Error: "Error",
  Stopped: "Stopped",
};

/** The state in words, e.g. "In-game" or "Paused · human break". */
export function statusText(status: AccountStatus): string {
  return STATUS_TEXT[status];
}

/** An account row's second line: its state, then the last error when there is one. */
export function statusLine(account: Pick<Account, "status" | "lastError">): string {
  const text = statusText(account.status);
  return account.lastError ? `${text} · ${account.lastError}` : text;
}

/** The name the owner knows the account by: its Steam persona, else the login. */
export function displayName(account: Pick<Account, "personaName" | "username">): string {
  const persona = account.personaName?.trim() ?? "";
  return persona === "" ? account.username : persona;
}

/** Lower case letters and digits only, so "Atlas" and "atlas.cards" compare as names. */
function squash(name: string): string {
  return name.toLowerCase().replace(/[^\p{L}\p{N}]/gu, "");
}

/** The login is worth showing only when the display name does not already say it. */
export function showsUsername(account: Pick<Account, "personaName" | "username">): boolean {
  const shown = squash(displayName(account));
  const login = squash(account.username);
  return shown === "" || (!login.includes(shown) && !shown.includes(login));
}

/** What the stored refresh token's state means for the owner, e.g. "Token expires in 5 d". */
export function tokenLabel(state: TokenState, expiresAt: number | null, nowMs: number): string {
  if (state === "expired") {
    return "Token expired";
  }
  if (state === "missing") {
    return "No token";
  }
  if (expiresAt === null) {
    return "Token expiring";
  }
  if (expiresAt * 1000 <= nowMs) {
    return "Token expired";
  }
  return `Token expires ${formatRelativeTime(new Date(expiresAt * 1000).toISOString(), new Date(nowMs))}`;
}

/** The token's time left alone ("expires in 140 d"), for a row already titled "Token". */
export function tokenCountdown(state: TokenState, expiresAt: number | null, nowMs: number): string {
  return tokenLabel(state, expiresAt, nowMs).replace(/^Token (?=expires )/, "");
}

/**
 * The one problem a row flags, worst first as on the attention card; null when
 * there is none. A worker error is not one: the status line already reads it.
 */
export function problemLabel(
  account: Pick<Account, "tokenState" | "tokenExpiresAt" | "health">,
  nowMs: number,
): string | null {
  if (account.tokenState !== "ok") {
    return tokenLabel(account.tokenState, account.tokenExpiresAt, nowMs);
  }
  return account.health?.familyView === true ? "Family View on" : null;
}

/** Card drops still to farm, e.g. "9 drops"; null unless farming with drops left. */
export function dropsChipLabel(account: Pick<Account, "farmCards" | "cardDrops">): string | null {
  const drops = account.farmCards ? dropsLeft(account) : null;
  if (drops === null || drops === 0) {
    return null;
  }
  return drops === 1 ? "1 drop" : `${drops} drops`;
}
