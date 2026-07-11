"use client";

import { useEffect, useState } from "react";

import { type Account } from "@/lib/api";

const RETRY_DELAY_MS = 5000;

export interface AccountsStream {
  accounts: Account[] | null;
  error: string | null;
  setError: (message: string | null) => void;
  // Increments on every push, so consumers can refetch derived data (e.g. logs).
  tick: number;
}

/**
 * Live account list over server-sent events; the backend pushes on change.
 * Shared by the dashboard and the manage page.
 */
export function useAccountsStream(): AccountsStream {
  const [accounts, setAccounts] = useState<Account[] | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [tick, setTick] = useState(0);

  useEffect(() => {
    let source: EventSource | null = null;
    let retryTimer: ReturnType<typeof setTimeout> | undefined;
    let closed = false;

    function connect() {
      source = new EventSource("/api/accounts/stream");
      source.onmessage = (event) => {
        setAccounts(JSON.parse(event.data) as Account[]);
        setError(null);
        setTick((value) => value + 1);
      };
      source.onerror = () => {
        source?.close();
        if (!closed) {
          setError("Connection lost — reconnecting…");
          retryTimer = setTimeout(connect, RETRY_DELAY_MS);
        }
      };
    }

    connect();
    return () => {
      closed = true;
      source?.close();
      if (retryTimer) {
        clearTimeout(retryTimer);
      }
    };
  }, []);

  return { accounts, error, setError, tick };
}
