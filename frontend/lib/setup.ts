import { SESSION_MAX_AGE_SECONDS } from "@/lib/session";
import { can, type Role } from "@/lib/users";

/**
 * The wizard's screens, in order. "admin" shows only while no user exists (it
 * needs no session); "done" only once the backend has closed the setup.
 */
export const SETUP_STEPS = ["admin", "welcome", "link", "notify", "preferences", "done"] as const;
export type SetupStep = (typeof SETUP_STEPS)[number];

/** The steps the progress indicator lists: the done screen is not one of them. */
export const INDICATOR_STEPS: readonly SetupStep[] = SETUP_STEPS.filter((step) => step !== "done");

/** Mirrors SetupState in backend/Setup/SetupStore.cs: a null date is still to do. */
export interface SetupState {
  disclaimerAcceptedAt: string | null;
  completedAt: string | null;
}

/**
 * Tells proxy.ts the wizard is behind us, so the dashboard never flashes
 * before a redirect. Only a hint: the backend keeps the real state and the
 * setup page checks it on every load.
 */
export const SETUP_COOKIE = "presence_setup";
export const SETUP_DONE = "done";

/** The setup cookie as the browser sets it once the backend has closed the setup. */
export function setupDoneCookie(secure: boolean): string {
  const attributes = `Path=/; Max-Age=${SESSION_MAX_AGE_SECONDS}; SameSite=Strict`;
  return `${SETUP_COOKIE}=${SETUP_DONE}; ${attributes}${secure ? "; Secure" : ""}`;
}

/**
 * What /setup shows a signed-in user: the dashboard once the setup is closed,
 * a waiting screen for a role that cannot finish it, else the wizard.
 */
export function setupScreen(role: Role, state: SetupState): "closed" | "pending" | "wizard" {
  if (state.completedAt !== null) return "closed";
  return can(role, "finishSetup") ? "wizard" : "pending";
}

export function isSetupStep(value: unknown): value is SetupStep {
  return SETUP_STEPS.some((step) => step === value);
}

function indexOf(step: SetupStep): number {
  return SETUP_STEPS.indexOf(step);
}

/** An instance with accounts but no accepted disclaimer predates the wizard: it only owes the disclaimer. */
export function owesOnlyDisclaimer(state: SetupState, accountCount: number): boolean {
  return state.disclaimerAcceptedAt === null && accountCount > 0;
}

/** The furthest step the server state lets the wizard show. */
function furthestStep(state: SetupState, accountCount: number): SetupStep {
  if (state.completedAt !== null) return "done";
  if (state.disclaimerAcceptedAt === null) return "welcome";
  return accountCount === 0 ? "link" : "preferences";
}

/**
 * The step to show on load: the one asked for in the URL when the server state
 * allows it, so a refresh stays put, else the first one still to do. A deep
 * link can never skip the disclaimer or the first account.
 */
export function resolveStep(
  requested: string | null,
  state: SetupState,
  accountCount: number,
): SetupStep {
  const furthest = furthestStep(state, accountCount);
  if (furthest === "done") return "done";
  // The admin step is behind for good once anyone can sign in.
  if (isSetupStep(requested) && requested !== "admin" && indexOf(requested) <= indexOf(furthest))
    return requested;
  // Notifications are optional, so their step is never "done" on the server: it is the first one left.
  return furthest === "preferences" ? "notify" : furthest;
}

export function nextStep(step: SetupStep): SetupStep {
  return SETUP_STEPS[indexOf(step) + 1] ?? step;
}

/** null on the first step, and after the admin step: the admin cannot be created twice. */
export function previousStep(step: SetupStep): SetupStep | null {
  const previous = SETUP_STEPS[indexOf(step) - 1];
  return previous === undefined || previous === "admin" ? null : previous;
}

/**
 * What Continue waits for: the disclaimer ticked, then a linked account.
 * Notifications and preferences are optional; the admin step submits its own form.
 */
export function canContinue(
  step: SetupStep,
  gate: { understood: boolean; accountCount: number },
): boolean {
  if (step === "admin") return false;
  if (step === "welcome") return gate.understood;
  if (step === "link") return gate.accountCount > 0;
  return true;
}

/** The view-transition type of a move: forward slides left, back slides right. */
export function stepDirection(from: SetupStep, to: SetupStep): "step-forward" | "step-back" {
  return indexOf(to) < indexOf(from) ? "step-back" : "step-forward";
}

/** The page URL of a step; the first ones keep the bare path (the admin step is never deep-linked). */
export function stepUrl(step: SetupStep): string {
  return step === "welcome" || step === "admin" ? "/setup" : `/setup?step=${step}`;
}
