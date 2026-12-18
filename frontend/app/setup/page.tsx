"use client";

import { useRouter } from "next/navigation";
import {
  addTransitionType,
  startTransition,
  useEffect,
  useEffectEvent,
  useState,
  ViewTransition,
} from "react";
import { ArrowLeft, ArrowRight, CornerDownLeft } from "lucide-react";

import {
  acceptDisclaimer,
  completeSetup,
  getMe,
  getSetup,
  isBootstrapNeeded,
  listAccounts,
  type Account,
} from "@/lib/api";
import {
  canContinue,
  INDICATOR_STEPS,
  nextStep,
  owesOnlyDisclaimer,
  previousStep,
  resolveStep,
  type SetupState,
  type SetupStep,
  setupDoneCookie,
  setupScreen,
  stepDirection,
  stepUrl,
} from "@/lib/setup";
import type { Me } from "@/lib/users";
import { Button } from "@/components/ui/button";
import { ErrorBanner } from "@/components/error-banner";
import { LogoMark } from "@/components/site-header";
import { CreateAdminStep } from "@/components/create-admin-step";
import { SetupPending } from "@/components/setup-pending";
import { ForcedPasswordChange } from "@/components/session-gate";
import { STEP_LABELS, StepIndicator } from "@/components/setup-progress";
import {
  DoneStep,
  LinkStep,
  NotifyStep,
  PreferencesStep,
  SETUP_HEADING_ID,
  WelcomeStep,
} from "@/components/setup-steps";

const STEP_MOTION = { "step-forward": "step-forward", "step-back": "step-back", default: "none" };

/** Keys typed here keep their own meaning: Enter only continues from the rest of the page. */
const OWN_ENTER = "a, button, select, textarea, form, input:not([type=checkbox])";

interface Snapshot {
  setup: SetupState;
  accounts: Account[];
}

type FirstScreen =
  | { kind: "admin" }
  | { kind: "pending" }
  | { kind: "closed" }
  | { kind: "password"; me: Me }
  | { kind: "wizard"; snapshot: Snapshot };

/** The admin step while no user exists (no session needed); else by role and setup state. */
async function loadFirstScreen(): Promise<FirstScreen> {
  if (await isBootstrapNeeded()) return { kind: "admin" };
  const [me, setup] = await Promise.all([getMe(), getSetup()]);
  // Every setup call but these two answers 403 until the temporary password is replaced.
  if (me.mustChangePassword) return { kind: "password", me };
  const screen = setupScreen(me.role, setup);
  // Only an admin reads the full account list: a visitor's has another shape.
  return screen === "wizard"
    ? { kind: screen, snapshot: { setup, accounts: await listAccounts() } }
    : { kind: screen };
}

/** Needs a session: a 401 goes to /login. */
async function fetchSnapshot(): Promise<Snapshot> {
  const [setup, accounts] = await Promise.all([getSetup(), listAccounts()]);
  return { setup, accounts };
}

function messageOf(err: unknown): string {
  return err instanceof Error ? err.message : "Request failed";
}

/** The backend has closed the setup: the proxy lets the dashboard through from now on. */
function rememberSetupDone(): void {
  document.cookie = setupDoneCookie(window.location.protocol === "https:");
}

function continueLabel(step: SetupStep, disclaimerOnly: boolean, webhookCount: number): string {
  if (disclaimerOnly) return "Accept and open the dashboard";
  if (step === "notify" && webhookCount === 0) return "Skip for now";
  if (step === "preferences") return "Finish setup";
  if (step === "done") return "Open the dashboard";
  return "Continue";
}

function announcement(step: SetupStep, linked: Account | null): string {
  if (step === "done") return "Setup complete.";
  const position = `Step ${INDICATOR_STEPS.indexOf(step) + 1} of ${INDICATOR_STEPS.length}: ${STEP_LABELS[step]}.`;
  return step === "link" && linked
    ? `${position} Linked ${linked.personaName ?? linked.username}.`
    : position;
}

export default function SetupPage(): React.JSX.Element {
  const router = useRouter();
  const [snapshot, setSnapshot] = useState<Snapshot | null>(null);
  const [step, setStep] = useState<SetupStep>("welcome");
  const [understood, setUnderstood] = useState(false);
  const [linkedNow, setLinkedNow] = useState<string | null>(null);
  const [webhookCount, setWebhookCount] = useState(0);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [pending, setPending] = useState(false);
  const [mustChange, setMustChange] = useState<Me | null>(null);

  function openDashboard(): void {
    rememberSetupDone();
    router.replace("/");
  }

  /** Keeps the server state and picks the step it allows; null when the setup is already closed. */
  function applySnapshot(loaded: Snapshot, requested: string | null): SetupStep | null {
    if (loaded.setup.completedAt !== null) {
      // Done on another browser (or before the upgrade): only this one's cookie was missing.
      rememberSetupDone();
      router.replace("/");
      return null;
    }
    setSnapshot(loaded);
    setUnderstood(loaded.setup.disclaimerAcceptedAt !== null);
    return resolveStep(requested, loaded.setup, loaded.accounts.length);
  }

  const showFirstStep = useEffectEvent((first: FirstScreen): void => {
    if (first.kind === "password") {
      setMustChange(first.me);
      return;
    }
    if (first.kind === "pending") {
      setPending(true);
      return;
    }
    if (first.kind === "closed") {
      // Done on another browser: only this one's cookie was missing.
      openDashboard();
      return;
    }
    const resolved =
      first.kind === "admin"
        ? "admin"
        : applySnapshot(first.snapshot, new URLSearchParams(window.location.search).get("step"));
    if (resolved === null) return;
    window.history.replaceState(null, "", stepUrl(resolved));
    setStep(resolved);
  });

  useEffect(() => {
    let cancelled = false;
    loadFirstScreen().then(
      (first) => {
        if (!cancelled) showFirstStep(first);
      },
      (err: unknown) => {
        if (!cancelled) setError(messageOf(err));
      },
    );
    return (): void => {
      cancelled = true;
    };
  }, []);

  async function handleAdminCreated(): Promise<void> {
    try {
      const resolved = applySnapshot(await fetchSnapshot(), null);
      if (resolved !== null) go(resolved);
    } catch (err) {
      setError(messageOf(err));
    }
  }

  const accountCount = snapshot?.accounts.length ?? 0;
  const disclaimerOnly = snapshot !== null && owesOnlyDisclaimer(snapshot.setup, accountCount);
  const linked =
    snapshot?.accounts.find((account) => account.username === linkedNow) ??
    snapshot?.accounts[0] ??
    null;
  const ready = snapshot !== null && canContinue(step, { understood, accountCount });
  const back = step === "done" || disclaimerOnly ? null : previousStep(step);

  function go(to: SetupStep): void {
    window.history.replaceState(null, "", stepUrl(to));
    // A new step starts at its top, even after scrolling down to the previous one's button.
    window.scrollTo({ top: 0 });
    startTransition(() => {
      addTransitionType(stepDirection(step, to));
      setStep(to);
    });
  }

  /** Runs a backend call with the buttons pending; null when it failed (the error shows). */
  async function attempt(call: () => Promise<SetupState>): Promise<SetupState | null> {
    setBusy(true);
    setError(null);
    try {
      const setup = await call();
      setSnapshot((current) => current && { ...current, setup });
      return setup;
    } catch (err) {
      setError(messageOf(err));
      return null;
    } finally {
      setBusy(false);
    }
  }

  async function advance(): Promise<void> {
    if (!snapshot || busy || !ready) return;
    if (step === "done") {
      openDashboard();
      return;
    }
    if (step === "welcome" && snapshot.setup.disclaimerAcceptedAt === null) {
      const setup = await attempt(acceptDisclaimer);
      if (setup === null) return;
      if (setup.completedAt !== null) {
        openDashboard();
        return;
      }
    }
    if (step === "preferences") {
      if ((await attempt(completeSetup)) === null) return;
      rememberSetupDone();
    }
    go(nextStep(step));
  }

  const continueOnEnter = useEffectEvent((event: KeyboardEvent): void => {
    if (event.key !== "Enter" || event.repeat || event.isComposing || event.defaultPrevented)
      return;
    if (event.target instanceof Element && event.target.closest(OWN_ENTER)) return;
    if (document.querySelector("dialog[open]")) return;
    event.preventDefault();
    void advance();
  });

  useEffect(() => {
    const listener = (event: KeyboardEvent): void => {
      continueOnEnter(event);
    };
    document.addEventListener("keydown", listener);
    return (): void => {
      document.removeEventListener("keydown", listener);
    };
  }, []);

  async function handleLinked(username: string | null): Promise<void> {
    try {
      const accounts = await listAccounts();
      setSnapshot((current) => current && { ...current, accounts });
      setLinkedNow(username ?? accounts.at(-1)?.username ?? null);
    } catch (err) {
      setError(messageOf(err));
    }
  }

  if (mustChange) {
    return (
      <ForcedPasswordChange
        me={mustChange}
        onChanged={() => {
          // The new password lifts the block: load the setup state again from the start.
          window.location.reload();
        }}
      />
    );
  }
  if (pending) return <SetupPending />;

  return (
    <div className="flex min-h-dvh flex-col">
      <header className="mx-auto flex h-[76px] w-full max-w-[1120px] items-center gap-8 px-5 sm:px-10">
        <span className="flex shrink-0 items-center gap-2.5 text-lg font-bold">
          <LogoMark className="size-8" />
          <span className="hidden xs:inline">Presence</span>
        </span>
        {(snapshot !== null || step === "admin") && !disclaimerOnly && (
          <StepIndicator current={step} />
        )}
      </header>

      <main
        aria-labelledby={snapshot || step === "admin" ? SETUP_HEADING_ID : undefined}
        className="mx-auto flex w-full max-w-[1120px] flex-1 flex-col gap-6 px-5 pt-8 pb-10 sm:px-10 sm:pt-14"
      >
        <ErrorBanner message={error} />
        {step === "admin" ? (
          <ViewTransition key="admin" enter={STEP_MOTION} exit={STEP_MOTION} default="none">
            <div className="flex flex-1 flex-col">
              <CreateAdminStep onCreated={() => void handleAdminCreated()} />
            </div>
          </ViewTransition>
        ) : snapshot === null ? (
          !error && (
            <div aria-hidden className="flex flex-col gap-4">
              <div className="h-4 w-40 rounded-full bg-card motion-safe:animate-pulse" />
              <div className="h-14 w-3/5 rounded-xl bg-card motion-safe:animate-pulse" />
              <div className="mt-6 h-64 rounded-tile bg-card motion-safe:animate-pulse" />
            </div>
          )
        ) : (
          <ViewTransition key={step} enter={STEP_MOTION} exit={STEP_MOTION} default="none">
            <div className="flex flex-1 flex-col">
              {step === "welcome" && (
                <WelcomeStep
                  understood={understood}
                  onUnderstoodChange={setUnderstood}
                  disclaimerOnly={disclaimerOnly}
                />
              )}
              {step === "link" && (
                <LinkStep
                  account={accountCount > 0 ? linked : null}
                  celebrate={linkedNow !== null}
                  onLinked={(username) => void handleLinked(username)}
                />
              )}
              {step === "notify" && <NotifyStep onCountChange={setWebhookCount} />}
              {step === "preferences" && <PreferencesStep accounts={snapshot.accounts} />}
              {step === "done" && <DoneStep />}
            </div>
          </ViewTransition>
        )}
      </main>

      {snapshot && (
        <footer className="sticky-actions sticky bottom-0 border-t border-divider bg-background/85 backdrop-blur-md">
          <div className="mx-auto flex w-full max-w-[1120px] items-center gap-3 px-5 py-4 sm:px-10">
            {back && (
              <Button
                variant="ghost"
                disabled={busy}
                onClick={() => {
                  go(back);
                }}
              >
                <ArrowLeft aria-hidden /> Back
              </Button>
            )}
            <span className="ml-auto hidden items-center gap-1.5 text-[13px] text-muted-foreground sm:flex">
              <kbd className="inline-flex items-center gap-1 rounded-md border border-border px-1.5 py-0.5 font-sans text-xs">
                Enter <CornerDownLeft aria-hidden className="size-3" />
              </kbd>
              {ready ? "to continue" : step === "welcome" ? "once you tick the box" : "once linked"}
            </span>
            <Button
              variant="primary"
              className="ml-auto h-11 px-6 text-[15px] sm:ml-0"
              disabled={!ready}
              pending={busy}
              onClick={() => void advance()}
            >
              {continueLabel(step, disclaimerOnly, webhookCount)}
              {!busy && <ArrowRight aria-hidden />}
            </Button>
          </div>
        </footer>
      )}

      <p aria-live="polite" className="sr-only">
        {snapshot || step === "admin" ? announcement(step, accountCount > 0 ? linked : null) : ""}
      </p>
    </div>
  );
}
