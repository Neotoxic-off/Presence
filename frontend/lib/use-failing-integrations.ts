"use client";

import { useEffect, useState } from "react";

import { listWebhooks, type Webhook } from "@/lib/api";
import { isFailing } from "@/lib/integrations";
import { toast } from "@/lib/toast";

const NONE: readonly Webhook[] = [];

/** Enabled integrations whose last post failed, read once; nothing for a role that cannot see them. */
export function useFailingIntegrations(canSee: boolean): readonly Webhook[] {
  const [failing, setFailing] = useState(NONE);

  useEffect(() => {
    if (!canSee) return;
    let active = true;
    listWebhooks().then(
      (list) => {
        if (active) setFailing(list.filter(isFailing));
      },
      (error: unknown) => {
        if (active)
          toast(`Integrations: ${error instanceof Error ? error.message : "Request failed"}`);
      },
    );
    return (): void => {
      active = false;
    };
  }, [canSee]);

  return canSee ? failing : NONE;
}
