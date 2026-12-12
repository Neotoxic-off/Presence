import { pauseAccount, resumeAccount, startAccount, stopAccount } from "@/lib/api";
import type { ToastAction } from "@/lib/toast";

/** The run-state buttons of an account. */
export type ControlAction = "start" | "stop" | "pause" | "resume";

export type ControlRequest = (username: string) => Promise<void>;

export const ACCOUNT_REQUESTS: Readonly<Record<ControlAction, ControlRequest>> = {
  start: startAccount,
  stop: stopAccount,
  pause: pauseAccount,
  resume: resumeAccount,
};

export interface ControlTarget {
  readonly username: string;
  /** What the toast calls the account: its persona name, else its username. */
  readonly name: string;
}

export interface ControlDeps {
  readonly requests: Readonly<Record<ControlAction, ControlRequest>>;
  readonly notify: (message: string, action: ToastAction) => void;
  /** The action in flight, then null once it settles. */
  readonly onPending: (action: ControlAction | null) => void;
  readonly onError: (message: string) => void;
}

/** Stop and pause can be taken back from their toast; start and resume show in the status. */
const UNDOABLE: Partial<Record<ControlAction, { done: string; undo: ControlAction }>> = {
  stop: { done: "Stopped", undo: "start" },
  pause: { done: "Paused", undo: "resume" },
};

/** Runs one action; after a stop or a pause, offers to undo it. Errors go to onError. */
export async function controlAccount(
  action: ControlAction,
  target: ControlTarget,
  deps: ControlDeps,
): Promise<void> {
  deps.onPending(action);
  try {
    await deps.requests[action](target.username);
  } catch (err) {
    deps.onError(err instanceof Error ? err.message : "Request failed");
    return;
  } finally {
    deps.onPending(null);
  }

  const undoable = UNDOABLE[action];
  if (!undoable) return;
  deps.notify(`${undoable.done} ${target.name}.`, {
    label: "Undo",
    run: () => {
      void controlAccount(undoable.undo, target, deps);
    },
  });
}
