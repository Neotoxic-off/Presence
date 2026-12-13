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

import { acceptDisclaimer, completeSetup, getSetup, listAccounts, type Account } from "@/lib/api";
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
  stepDirection,
  stepUrl,
} from "@/lib/setup";
import { Button } from "@/components/ui/button";
import { ErrorBanner } from "@/components/error-banner";
import { LogoMark } from "@/components/site-header";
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

  function openDashboard(): void {
    rememberSetupDone();
    router.replace("/");
  }

  useEffect(() => {
    let cancelled = false;
    Promise.all([getSetup(), listAccounts()]).then(
      ([setup, accounts]) => {
        if (cancelled) return;
        if (setup.completedAt !== null) {
          // Done on another browser: only this one's cookie was missing.
          rememberSetupDone();
          router.replace("/");
          return;
        }
        const requested = new URLSearchParams(window.location.search).get("step");
        const resolved = resolveStep(requested, setup, accounts.length);
        window.history.replaceState(null, "", stepUrl(resolved));
        setSnapshot({ setup, accounts });
        setUnderstood(setup.disclaimerAcceptedAt !== null);
        setStep(resolved);
      },
      (err: unknown) => {
        if (!cancelled) setError(messageOf(err));
      },
    );
    return (): void => {
      cancelled = true;
    };
  }, [router]);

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

  return (
    <div className="flex min-h-dvh flex-col">
      <header className="mx-auto flex h-[76px] w-full max-w-[1120px] items-center gap-8 px-5 sm:px-10">
        <span className="flex shrink-0 items-center gap-2.5 text-lg font-bold">
          <LogoMark className="size-8" />
          <span className="hidden xs:inline">Presence</span>
        </span>
        {snapshot && !disclaimerOnly && <StepIndicator current={step} />}
      </header>

      <main
        aria-labelledby={snapshot ? SETUP_HEADING_ID : undefined}
        className="mx-auto flex w-full max-w-[1120px] flex-1 flex-col gap-6 px-5 pt-8 pb-10 sm:px-10 sm:pt-14"
      >
        <ErrorBanner message={error} />
        {snapshot === null ? (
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
              // The integrations panel's own primary action is "Add integration": one pink button per screen.
              variant={step === "notify" ? "default" : "primary"}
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
        {snapshot ? announcement(step, accountCount > 0 ? linked : null) : ""}
      </p>
    </div>
  );
}
