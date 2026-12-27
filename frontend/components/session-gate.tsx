"use client";

import { createContext, useContext, useEffect, useState } from "react";
import { usePathname, useRouter } from "next/navigation";
import { LogOut } from "lucide-react";

import { getMe } from "@/lib/api";
import { currentSubscription, forgetDevice, rebindDevice } from "@/lib/push";
import { toast } from "@/lib/toast";
import { can, type Capability, canOpen, type Me } from "@/lib/users";
import { Button } from "@/components/ui/button";
import { Card, CardContent } from "@/components/ui/card";
import { ChangePasswordForm } from "@/components/change-password-form";
import { LogoMark } from "@/components/site-header";

/** Pages that work without a session: the wizard's first step creates the first admin. */
const OPEN_PATHS = new Set(["/login", "/setup"]);

const MeContext = createContext<Me | null>(null);

/** The signed-in user; null while loading or on the open pages. Only hides UI: the backend decides. */
export function useMe(): Me | null {
  return useContext(MeContext);
}

/** Whether the signed-in user may do `capability`: false while loading. Hides or disables UI only. */
export function useCan(capability: Capability): boolean {
  return can(useMe()?.role, capability);
}

/** Full page load on purpose: every piece of the signed-out user's state goes with it. */
export async function signOut(): Promise<void> {
  // While the session still works: a signed-out phone must stop getting pushes.
  await forgetDevice(await currentSubscription().catch(() => null));
  await fetch("/auth/logout", { method: "POST" }).catch(() => undefined);
  window.location.replace(new URL("/login", window.location.origin));
}

/** Also shown by the setup page, which lives outside this gate. */
export function ForcedPasswordChange({
  me,
  onChanged,
}: {
  me: Me;
  onChanged: () => void;
}): React.JSX.Element {
  return (
    <main className="flex min-h-dvh items-center justify-center px-6 py-10">
      <div className="w-full max-w-sm space-y-8">
        <div className="flex flex-col items-center gap-4 text-center">
          <LogoMark className="size-14" />
          <h1 className="text-[32px] leading-tight font-extrabold tracking-[-0.02em]">
            Choose your password
          </h1>
          <p className="text-muted-foreground">
            {me.username}, you signed in with a temporary password. Pick your own to go on.
          </p>
        </div>
        <Card className="rounded-tile">
          <CardContent className="p-7">
            <ChangePasswordForm username={me.username} forced onChanged={onChanged} />
          </CardContent>
        </Card>
        <Button variant="ghost" className="mx-auto flex" onClick={() => void signOut()}>
          <LogOut aria-hidden /> Sign out
        </Button>
      </div>
    </main>
  );
}

/**
 * Loads who is signed in for every page but the open ones, shows the forced
 * password change while the backend asks for it, and sends a role away from
 * pages it cannot use.
 */
export function SessionGate({ children }: { children: React.ReactNode }): React.JSX.Element | null {
  const pathname = usePathname();
  const router = useRouter();
  const open = OPEN_PATHS.has(pathname);
  const [me, setMe] = useState<Me | null>(null);

  useEffect(() => {
    if (open) return;
    let cancelled = false;
    getMe().then(
      (user) => {
        if (!cancelled) setMe(user);
      },
      () => {
        // A 401 already went to /login; any other failure leaves the role-based hiding off, the backend still refuses.
      },
    );
    return (): void => {
      cancelled = true;
    };
  }, [open]);

  const current = open ? null : me;
  const allowed = current === null || canOpen(current.role, pathname);

  useEffect(() => {
    if (!allowed) router.replace("/");
  }, [allowed, router]);

  // Not before a pending password change: the push routes refuse until then.
  const signedIn = current !== null && !current.mustChangePassword;
  useEffect(() => {
    if (!signedIn) return;
    // Best effort: a failure only means this browser could lose its pushes on the next "sign out other sessions".
    currentSubscription()
      .then(rebindDevice)
      .catch(() => undefined);
  }, [signedIn]);

  if (current?.mustChangePassword) {
    return (
      <ForcedPasswordChange
        me={current}
        onChanged={() => {
          setMe({ ...current, mustChangePassword: false });
          toast("Password changed.");
        }}
      />
    );
  }
  return allowed ? <MeContext value={current}>{children}</MeContext> : null;
}
