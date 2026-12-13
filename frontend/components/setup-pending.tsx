"use client";

import { Hourglass, LogOut } from "lucide-react";

import { Button } from "@/components/ui/button";
import { signOut } from "@/components/session-gate";
import { LogoMark } from "@/components/site-header";

/** For an operator or visitor who signs in before an admin has finished the setup wizard. */
export function SetupPending(): React.JSX.Element {
  return (
    <main className="flex min-h-dvh items-center justify-center px-6 py-10">
      <div className="flex w-full max-w-md flex-col items-center gap-6 text-center">
        <LogoMark className="size-14" />
        <span
          aria-hidden
          className="grid size-12 place-items-center rounded-full bg-secondary text-muted-foreground [&_svg]:size-5"
        >
          <Hourglass />
        </span>
        <h1 className="text-[32px] leading-tight font-extrabold tracking-[-0.02em] text-balance">
          An admin has not finished the setup yet
        </h1>
        <p className="text-pretty text-muted-foreground">
          Presence opens for you once they have. Sign in again later.
        </p>
        <Button variant="outline" onClick={() => void signOut()}>
          <LogOut aria-hidden /> Sign out
        </Button>
      </div>
    </main>
  );
}
