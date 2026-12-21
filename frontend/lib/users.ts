import {
  arrayOf,
  isBoolean,
  isString,
  nullable,
  objectOf,
  oneOf,
  type Guard,
} from "@/lib/json-guards";

/** Ordered by power, as in backend/Users/UserRecord.cs: a role can do everything the ones before it can. */
export const ROLES = ["Visitor", "Operator", "Admin"] as const;
export type Role = (typeof ROLES)[number];

export const isRole: Guard<Role> = oneOf(ROLES);

/** Mirror UserRules in backend/Users/UserRecord.cs. */
export const MIN_PASSWORD_LENGTH = 15;
export const MAX_PASSWORD_LENGTH = 128;
const USERNAME_PATTERN = /^[A-Za-z0-9_.-]{3,32}$/;
const STRONG_PASSWORD_LENGTH = 20;

export const ROLE_DESCRIPTIONS: Readonly<Record<Role, string>> = {
  Admin: "Everything, including users, backups, webhooks and linking accounts.",
  Operator: "Starts and stops accounts, picks games, goals, farming and claims.",
  Visitor: "Read-only view of the Steam accounts linked to them.",
};

/** The signed-in user, from GET /api/auth/me. */
export interface Me {
  id: string;
  username: string;
  role: Role;
  accounts: string[];
  mustChangePassword: boolean;
  /** The running Presence version: the VERSION file, or "dev" for a local build. */
  version: string;
}

/** A user as Settings → Users lists them: never the hash. */
export interface User extends Omit<Me, "version"> {
  createdAt: string;
  updatedAt: string;
  /** When they last signed in, kept after they sign out; null if they never did. */
  lastSignInAt: string | null;
  /** The temporary password is past its 72 hours: it no longer signs in, a reset issues a new one. */
  temporaryPasswordExpired: boolean;
}

/** A created or reset user, with the temporary password the backend shows this once. */
export interface TemporaryPassword {
  user: User;
  temporaryPassword: string;
}

export const isMe = objectOf<Me>({
  id: isString,
  username: isString,
  role: isRole,
  accounts: arrayOf(isString),
  mustChangePassword: isBoolean,
  version: isString,
});

export const isUser = objectOf<User>({
  id: isString,
  username: isString,
  role: isRole,
  accounts: arrayOf(isString),
  mustChangePassword: isBoolean,
  createdAt: isString,
  updatedAt: isString,
  lastSignInAt: nullable(isString),
  temporaryPasswordExpired: isBoolean,
});

export const isUserList: Guard<User[]> = arrayOf(isUser);

export const isTemporaryPassword = objectOf<TemporaryPassword>({
  user: isUser,
  temporaryPassword: isString,
});

/** The ready-to-send message for a new or reset user: where to sign in, with what, and what comes next. */
export function inviteMessage(origin: string, username: string, temporaryPassword: string): string {
  return [
    "Your Presence sign-in:",
    `Address: ${origin}/login`,
    `Username: ${username}`,
    `Temporary password: ${temporaryPassword}`,
    "You choose your own password at the first sign-in.",
  ].join("\n");
}

/**
 * The lowest role the backend lets do each thing, from the role matrix in
 * backend/tests/Presence.Tests/EndpointPolicyTests.cs. The UI hides or
 * disables a control from this table only; the backend still decides.
 */
const CAPABILITIES = {
  /** /api/accounts/{username}/... reads, notifications, free games list. */
  viewOwnAccounts: "Visitor",
  /** The fleet pages (/manage, /accounts/*) and their reads, security insights included. */
  viewFleet: "Operator",
  /** Start, stop, pause, games, goals, settings, card farming, free-game and Points Shop claims. */
  runAccounts: "Operator",
  /** Add and re-link with a QR code (/api/links). */
  linkAccounts: "Admin",
  deleteAccounts: "Admin",
  /** Revoke a Steam sign-in (security/sessions/{id}/revoke). */
  revokeDevices: "Admin",
  /** Settings: users, integrations, backup and restore. */
  manageSettings: "Admin",
  /** Settings → API tokens (/api/tokens): no visitor holds one. */
  manageApiTokens: "Operator",
  /** The audit trail (/api/audit), in Settings and on the account page. */
  readAudit: "Admin",
  /** The key redeemer (/api/accounts/{username}/keys): its results are sensitive. */
  redeemKeys: "Admin",
  /** Claim the free DLC and remove licenses Presence added: both change the library on Steam. */
  changeLibrary: "Admin",
  /** Run the discovery queue now (discovery-queue/clear); its opt-in switch is runAccounts. */
  clearDiscoveryQueue: "Admin",
  /** Rename the Steam profile (profile/name). */
  editProfile: "Admin",
  /** The setup wizard's disclaimer and completion. */
  finishSetup: "Admin",
  /** The Fleet page (/admin) and GET /api/admin/metrics: sessions and process figures. */
  viewMetrics: "Admin",
} as const satisfies Record<string, Role>;

export type Capability = keyof typeof CAPABILITIES;

/** True when `role` may do `capability`; a role inherits the rights of the ones below it. Unknown role: false. */
export function can(role: Role | undefined, capability: Capability): boolean {
  return role !== undefined && ROLES.indexOf(role) >= ROLES.indexOf(CAPABILITIES[capability]);
}

/** Why the username is refused, or null when the backend will take it. */
export function usernameProblem(username: string): string | null {
  return USERNAME_PATTERN.test(username)
    ? null
    : "Use 3 to 32 characters: letters, digits, _ . or -";
}

/** Why the new password is refused, or null when it may be sent. */
export function passwordProblem(password: string, confirmation: string): string | null {
  if (password.length < MIN_PASSWORD_LENGTH)
    return `Use at least ${String(MIN_PASSWORD_LENGTH)} characters`;
  if (password.length > MAX_PASSWORD_LENGTH)
    return `Use at most ${String(MAX_PASSWORD_LENGTH)} characters`;
  if (password !== confirmation) return "The two passwords differ";
  return null;
}

/**
 * A length-based hint, as NIST SP 800-63B advises: no composition rules,
 * longer is stronger. "weak" is anything the backend would refuse.
 */
export function passwordStrength(password: string): "weak" | "fair" | "strong" {
  if (password.length < MIN_PASSWORD_LENGTH || password.length > MAX_PASSWORD_LENGTH) return "weak";
  return password.length >= STRONG_PASSWORD_LENGTH ? "strong" : "fair";
}

/** The backend refuses to remove the last admin; the list disables the controls that would. */
export function isLastAdmin(users: readonly User[], user: User): boolean {
  return user.role === "Admin" && users.filter((other) => other.role === "Admin").length === 1;
}

/** The pages a role may open; the backend refuses the rest anyway. */
export function canOpen(role: Role | undefined, path: string): boolean {
  if (path.startsWith("/settings")) return can(role, "manageApiTokens");
  if (path.startsWith("/admin")) return can(role, "viewMetrics");
  if (path.startsWith("/manage") || path.startsWith("/accounts")) return can(role, "viewFleet");
  return true;
}
