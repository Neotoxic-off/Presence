/** How long a toast stays before it leaves on its own. */
export const TOAST_DURATION_MS = 5000;
/** How long a leaving toast stays in the list, so its fade-out can play. */
export const TOAST_EXIT_MS = 120;

export interface ToastAction {
  readonly label: string;
  readonly run: () => void;
}

export interface Toast {
  readonly id: number;
  readonly message: string;
  readonly action: ToastAction | undefined;
  /** Dismissed and fading out; removed after TOAST_EXIT_MS. */
  readonly leaving: boolean;
}

/** Runs `run` after `delayMs` and returns a function that cancels it. */
export type Schedule = (run: () => void, delayMs: number) => () => void;

/** The current time in milliseconds. */
export type Clock = () => number;

export interface ToastStore {
  readonly push: (message: string, action?: ToastAction) => number;
  readonly dismiss: (id: number) => void;
  /** Holds the auto-dismiss, e.g. while the pointer or focus is on the toast. */
  readonly pause: (id: number) => void;
  /** Restarts the auto-dismiss with the time left when it was paused. */
  readonly resume: (id: number) => void;
  readonly subscribe: (listener: () => void) => () => void;
  readonly getSnapshot: () => readonly Toast[];
}

const scheduleWithTimeout: Schedule = (run, delayMs) => {
  const handle = setTimeout(run, delayMs);
  return (): void => {
    clearTimeout(handle);
  };
};

/** A list of toasts for useSyncExternalStore; each leaves after TOAST_DURATION_MS. */
export function createToastStore(
  schedule: Schedule = scheduleWithTimeout,
  now: Clock = Date.now,
): ToastStore {
  let toasts: readonly Toast[] = [];
  let nextId = 1;
  const listeners = new Set<() => void>();
  const timers = new Map<number, () => void>();
  /** When each shown toast auto-dismisses, while its timer runs. */
  const deadlines = new Map<number, number>();
  /** Time left of each paused toast. */
  const remaining = new Map<number, number>();

  function publish(next: readonly Toast[]): void {
    toasts = next;
    for (const listener of listeners) {
      listener();
    }
  }

  function remove(id: number): void {
    timers.delete(id);
    publish(toasts.filter((toast) => toast.id !== id));
  }

  function dismiss(id: number): void {
    if (!toasts.some((toast) => toast.id === id && !toast.leaving)) return;
    timers.get(id)?.();
    deadlines.delete(id);
    remaining.delete(id);
    publish(toasts.map((toast) => (toast.id === id ? { ...toast, leaving: true } : toast)));
    timers.set(
      id,
      schedule(() => {
        remove(id);
      }, TOAST_EXIT_MS),
    );
  }

  function autoDismiss(id: number, delayMs: number): void {
    deadlines.set(id, now() + delayMs);
    timers.set(
      id,
      schedule(() => {
        dismiss(id);
      }, delayMs),
    );
  }

  function push(message: string, action?: ToastAction): number {
    const id = nextId++;
    publish([...toasts, { id, message, action, leaving: false }]);
    autoDismiss(id, TOAST_DURATION_MS);
    return id;
  }

  function pause(id: number): void {
    const deadline = deadlines.get(id);
    if (deadline === undefined) return;
    timers.get(id)?.();
    deadlines.delete(id);
    remaining.set(id, Math.max(0, deadline - now()));
  }

  function resume(id: number): void {
    const left = remaining.get(id);
    if (left === undefined) return;
    remaining.delete(id);
    autoDismiss(id, left);
  }

  function subscribe(listener: () => void): () => void {
    listeners.add(listener);
    return (): void => {
      listeners.delete(listener);
    };
  }

  return { push, dismiss, pause, resume, subscribe, getSnapshot: () => toasts };
}

/** The app's toasts, rendered by <Toaster />. */
export const toastStore: ToastStore = createToastStore();

/** Shows `message` bottom-right for 5 s, with an optional action such as Undo. Returns its id. */
export function toast(message: string, action?: ToastAction): number {
  return toastStore.push(message, action);
}
