"use client";

import { useState } from "react";

import { ACCOUNT_REQUESTS, controlAccount, type ControlAction } from "@/lib/account-control";
import type { Account } from "@/lib/api";
import { toast } from "@/lib/toast";

export interface AccountControl {
  /** The action in flight, for its button's spinner. */
  pending: ControlAction | null;
  control: (action: ControlAction) => void;
}

/** Start, stop, pause and resume one account; stop and pause toast an Undo. */
export function useAccountControl(
  account: Account,
  onError: (message: string) => void,
): AccountControl {
  const [pending, setPending] = useState<ControlAction | null>(null);

  function control(action: ControlAction): void {
    void controlAccount(
      action,
      { username: account.username, name: account.personaName ?? account.username },
      { requests: ACCOUNT_REQUESTS, notify: toast, onPending: setPending, onError },
    );
  }

  return { pending, control };
}
