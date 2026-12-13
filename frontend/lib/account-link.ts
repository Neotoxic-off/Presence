import { ApiError, type LinkProgress, type LinkStart, type LinkStatus } from "@/lib/api";

const LINK_POLL_INTERVAL_MS = 2_000;
/** One failed poll (a network blip, a backend restart) is retried on the next tick. */
const MAX_FAILED_POLLS = 2;
const SIGN_IN_GONE = "This sign-in is gone — get a new code";
const ACCOUNT_GONE = "This account no longer exists";

/** What the QR dialog shows; "starting" until the backend hands out the first code. */
export interface LinkView {
  phase: "starting" | LinkStatus;
  qrImage: string | null;
  username: string | null;
  error: string | null;
  /** When the sign-in expires (ISO date); null until the backend hands out the first code. */
  expiresAt: string | null;
}

export interface LinkClient {
  start: (username: string | null) => Promise<LinkStart>;
  poll: (id: string) => Promise<LinkProgress>;
  cancel: (id: string) => Promise<void>;
}

export interface LinkSessionOptions {
  /** null adds a new account; a username re-links that one. */
  username: string | null;
  client: LinkClient;
  /** Aborted when the dialog closes. */
  signal: AbortSignal;
  wait: (milliseconds: number) => Promise<void>;
  onChange: (view: LinkView) => void;
}

function nextView(view: LinkView, progress: LinkProgress): LinkView {
  return {
    phase: progress.status,
    // A poll without a code keeps the current one on screen.
    qrImage: progress.qrImage ?? view.qrImage,
    username: progress.username ?? view.username,
    error: progress.error,
    expiresAt: view.expiresAt,
  };
}

/** `notFound` replaces the bare "404 Not Found" of a sign-in or account that is gone. */
function errorText(err: unknown, notFound: string): string {
  if (err instanceof ApiError && err.status === 404) return notFound;
  return err instanceof Error ? err.message : "Request failed";
}

function failedView(view: LinkView, err: unknown, notFound: string): LinkView {
  return { ...view, phase: "failed", error: errorText(err, notFound) };
}

/** Nothing reaches the dialog once it is closed. */
function emitter({ signal, onChange }: LinkSessionOptions): (view: LinkView) => void {
  return (view) => {
    if (!signal.aborted) onChange(view);
  };
}

/** False once the dialog is closed, before or during the wait. */
async function waitForNextPoll({ signal, wait }: LinkSessionOptions): Promise<boolean> {
  if (signal.aborted) return false;
  await wait(LINK_POLL_INTERVAL_MS);
  return !signal.aborted;
}

/** Polls until Steam settles the sign-in; returns the last status the backend reported. */
async function pollUntilSettled(
  id: string,
  first: LinkView,
  options: LinkSessionOptions,
): Promise<LinkStatus> {
  const emit = emitter(options);
  let view = first;
  let failedPolls = 0;
  emit(view);
  while (await waitForNextPoll(options)) {
    let progress: LinkProgress;
    try {
      progress = await options.client.poll(id);
    } catch (err) {
      failedPolls += 1;
      if (failedPolls < MAX_FAILED_POLLS) continue;
      emit(failedView(view, err, SIGN_IN_GONE));
      return "pending";
    }
    failedPolls = 0;
    view = nextView(view, progress);
    emit(view);
    if (progress.status !== "pending") return progress.status;
  }
  return "pending";
}

/**
 * One QR sign-in, from the first code to linked, expired or failed. Closing the
 * dialog (abort) or two failed polls in a row cancel a sign-in Steam still waits on.
 */
export async function runLinkSession(options: LinkSessionOptions): Promise<void> {
  const emit = emitter(options);
  const starting: LinkView = {
    phase: "starting",
    qrImage: null,
    username: options.username,
    error: null,
    expiresAt: null,
  };
  emit(starting);

  let started: LinkStart;
  try {
    started = await options.client.start(options.username);
  } catch (err) {
    emit(failedView(starting, err, ACCOUNT_GONE));
    return;
  }

  const first: LinkView = {
    ...starting,
    phase: "pending",
    qrImage: started.qrImage,
    expiresAt: started.expiresAt,
  };
  const status = await pollUntilSettled(started.id, first, options);
  if (status === "pending") {
    // Best effort: an unscanned sign-in also expires on the backend by itself.
    await options.client.cancel(started.id).catch(() => undefined);
  }
}

/** What the dialog says after adding accounts in a row, e.g. "Linked alice and bob." */
export function linkedText(usernames: readonly string[]): string {
  const last = usernames.at(-1);
  if (last === undefined) return "Account linked.";
  const before = usernames.slice(0, -1);
  return before.length === 0 ? `Linked ${last}.` : `Linked ${before.join(", ")} and ${last}.`;
}
