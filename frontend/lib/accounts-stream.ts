import { type Account, isAccountList } from "@/lib/api";
import { demoAccount, demoEnabled } from "@/lib/demo";

export const ACCOUNTS_STREAM_URL = "/api/accounts/stream";
export const RETRY_DELAY_MS = 5000;
export const CONNECTION_LOST_MESSAGE = "Connection lost — reconnecting…";
export const UNEXPECTED_PAYLOAD_MESSAGE = "The account stream sent an unexpected payload";

export interface Closable {
  close: () => void;
}

/** Opens a server-sent event stream; the browser's EventSource in production. */
export type OpenStream = (
  url: string,
  onMessage: (data: string) => void,
  onError: () => void,
) => Closable;

export interface AccountsHandlers {
  onAccounts: (accounts: Account[]) => void;
  onError: (message: string) => void;
}

export function openEventSource(
  url: string,
  onMessage: (data: string) => void,
  onError: () => void,
): Closable {
  const source = new EventSource(url);
  // Server-sent event data is always text.
  source.onmessage = (event: MessageEvent<string>): void => {
    onMessage(event.data);
  };
  source.onerror = onError;
  return source;
}

/** The pushed list, plus the client-side demo account when it is on; null on a malformed push. */
export function accountsFromMessage(data: string, withDemo: boolean): Account[] | null {
  const pushed: unknown = JSON.parse(data);
  if (!isAccountList(pushed)) {
    return null;
  }
  // The demo account is client-side only; the backend knows nothing of it.
  return withDemo ? [...pushed, demoAccount()] : pushed;
}

/** Follows the live account list and reconnects after a drop; returns the unsubscribe. */
export function subscribeToAccounts(
  handlers: AccountsHandlers,
  open: OpenStream = openEventSource,
): () => void {
  let source: Closable | null = null;
  let retryTimer: ReturnType<typeof setTimeout> | undefined;
  let closed = false;

  function onMessage(data: string): void {
    const accounts = accountsFromMessage(data, demoEnabled());
    if (accounts === null) {
      handlers.onError(UNEXPECTED_PAYLOAD_MESSAGE);
      return;
    }
    handlers.onAccounts(accounts);
  }

  function onError(): void {
    source?.close();
    if (!closed) {
      handlers.onError(CONNECTION_LOST_MESSAGE);
      retryTimer = setTimeout(connect, RETRY_DELAY_MS);
    }
  }

  function connect(): void {
    source = open(ACCOUNTS_STREAM_URL, onMessage, onError);
  }

  connect();
  return (): void => {
    closed = true;
    source?.close();
    clearTimeout(retryTimer);
  };
}
