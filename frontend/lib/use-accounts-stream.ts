"use client";

import { useEffect, useState } from "react";

import { subscribeToAccounts } from "@/lib/accounts-stream";
import { type Account } from "@/lib/api";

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

  useEffect(
    () =>
      subscribeToAccounts({
        onAccounts: (pushed: Account[]): void => {
          setAccounts(pushed);
          setError(null);
          setTick((value) => value + 1);
        },
        onError: setError,
      }),
    [],
  );

  return { accounts, error, setError, tick };
}
