"use client";

import { useEffect, useRef, useState } from "react";
import {
  BellRing,
  Check,
  Gift,
  Play,
  QrCode,
  Scale,
  ShieldCheck,
  SlidersHorizontal,
} from "lucide-react";

import { listFreeGames, setFreeGamesAutoClaim, updateAccount, type Account } from "@/lib/api";
import { toast } from "@/lib/toast";
import { cn } from "@/lib/utils";
import { LinkPanel } from "@/components/link-dialog";
import { PlayerAvatar } from "@/components/player-avatar";
import { DrawnCheck } from "@/components/setup-progress";
import { IntegrationsPanel } from "@/components/integrations-panel";

/** Shown in the wizard only, word for word as in the README. */
const DISCLAIMER =
  "Presence is not affiliated with Valve. Idling and running several accounts may break the Steam Subscriber Agreement; use it on your own accounts and at your own risk.";

const BURST_ANGLES = [0, 45, 90, 135, 180, 225, 270, 315];
/** Pastels for small marks only: pink stays the primary action's. */
const BURST_COLORS = ["bg-lavender", "bg-mint", "bg-peach", "bg-foreground"];

export const SETUP_HEADING_ID = "setup-heading";

function messageOf(err: unknown): string {
  return err instanceof Error ? err.message : "Request failed";
}

interface StepHeaderProps {
  eyebrow: string;
  title: string;
  lead: React.ReactNode;
  centered?: boolean;
}

/** The step's title; focus moves to it when the step shows, so a screen reader starts there. */
export function StepHeader({
  eyebrow,
  title,
  lead,
  centered = false,
}: StepHeaderProps): React.JSX.Element {
  const heading = useRef<HTMLHeadingElement>(null);
  useEffect(() => {
    heading.current?.focus({ preventScroll: true });
  }, []);

  return (
    <header className={cn("flex flex-col gap-3", centered && "items-center text-center")}>
      <p className="shelf-title">{eyebrow}</p>
      <h1
        id={SETUP_HEADING_ID}
        ref={heading}
        tabIndex={-1}
        className="text-[36px] leading-[1.04] font-extrabold tracking-[-0.02em] text-balance focus-visible:shadow-none focus-visible:outline-none sm:text-[52px]"
      >
        {title}
      </h1>
      <p className="max-w-[58ch] text-lg text-pretty text-muted-foreground">{lead}</p>
    </header>
  );
}

/** A ring and pastel dots thrown out once around `children`. */
function SuccessBurst({ children }: { children: React.ReactNode }): React.JSX.Element {
  return (
    <span className="relative grid place-items-center">
      <span
        aria-hidden
        className="pointer-events-none absolute inset-0 animate-burst-ring rounded-full border-2 border-foreground/70"
      />
      {BURST_ANGLES.map((angle, index) => (
        <span
          key={angle}
          aria-hidden
          className={cn(
            "pointer-events-none absolute top-1/2 left-1/2 -mt-[5px] -ml-[5px] size-2.5 animate-burst-dot rounded-full",
            BURST_COLORS[index % BURST_COLORS.length],
          )}
          style={{ "--angle": `${angle}deg` }}
        />
      ))}
      {children}
    </span>
  );
}

interface PlanItem {
  icon: React.ReactNode;
  title: string;
  text: string;
}

const PLAN: PlanItem[] = [
  {
    icon: <QrCode />,
    title: "Link a Steam account",
    text: "Scan a QR code with the Steam app. Presence never asks for a password.",
  },
  {
    icon: <BellRing />,
    title: "Get notified",
    text: "Optional: Discord, Telegram, Slack… hear when an account needs you.",
  },
  {
    icon: <SlidersHorizontal />,
    title: "Pick your defaults",
    text: "Free games and start-up, changeable any time.",
  },
];

interface WelcomeStepProps {
  understood: boolean;
  onUnderstoodChange: (understood: boolean) => void;
  /** An instance from before the wizard: the disclaimer is all it shows. */
  disclaimerOnly: boolean;
}

export function WelcomeStep({
  understood,
  onUnderstoodChange,
  disclaimerOnly,
}: WelcomeStepProps): React.JSX.Element {
  const disclaimer = (
    <section
      aria-labelledby="disclaimer-title"
      // First on a phone: it holds the one thing this step needs.
      className="order-first flex flex-col lg:order-none rounded-tile border border-border bg-card p-6 shadow-surface sm:p-7"
    >
      <div className="flex items-center gap-3">
        <span className="grid size-10 place-items-center rounded-full bg-secondary text-peach [&_svg]:size-5">
          <Scale aria-hidden />
        </span>
        <h2 id="disclaimer-title" className="text-lg font-bold">
          Read this first
        </h2>
      </div>
      <p id="disclaimer-text" className="mt-4 text-[15px] leading-relaxed text-foreground/90">
        {DISCLAIMER}
      </p>
      <label className="mt-6 flex cursor-pointer items-center gap-3 rounded-xl border border-border bg-secondary/60 px-4 py-3.5 transition-colors duration-base hover:border-input has-checked:border-foreground">
        <input
          type="checkbox"
          checked={understood}
          aria-describedby="disclaimer-text"
          onChange={(event) => {
            onUnderstoodChange(event.target.checked);
          }}
          className="size-5 shrink-0 cursor-pointer accent-[var(--foreground)]"
        />
        <span className="font-semibold">I understand</span>
      </label>
    </section>
  );

  if (disclaimerOnly) {
    return (
      <div className="flex flex-col gap-10">
        <StepHeader
          eyebrow="Before you go on"
          title="One thing first."
          lead="Presence now asks every instance to accept this once. Your accounts keep running in the meantime."
        />
        <div className="max-w-xl">{disclaimer}</div>
      </div>
    );
  }

  return (
    <div className="flex flex-col gap-10">
      <StepHeader
        eyebrow="Welcome to Presence"
        title="Let's get your accounts in-game."
        lead="Three short steps: link a Steam account, get notified on Discord, Telegram, Slack… if you like, pick a few defaults. About two minutes."
      />
      <div className="grid items-start gap-8 lg:grid-cols-[1fr_minmax(0,440px)]">
        <ol className="flex flex-col gap-3">
          {PLAN.map((item, index) => (
            <li
              key={item.title}
              className="flex animate-rise items-center gap-4 rounded-tile border border-divider px-5 py-4"
              style={{ "--i": index + 1 }}
            >
              <span className="grid size-11 shrink-0 place-items-center rounded-full bg-secondary text-foreground [&_svg]:size-5">
                {item.icon}
              </span>
              <span className="min-w-0">
                <span className="block font-semibold">
                  <span className="text-muted-foreground tabular-nums">{index + 1}. </span>
                  {item.title}
                </span>
                <span className="block text-[13px] text-muted-foreground">{item.text}</span>
              </span>
            </li>
          ))}
        </ol>
        {disclaimer}
      </div>
    </div>
  );
}

const SCAN_STEPS = [
  "Open the Steam app on your phone.",
  "Tap the Steam Guard shield.",
  "Choose “Scan a QR code” and point it here.",
];

interface LinkStepProps {
  /** The account to show as linked; null while none is. */
  account: Account | null;
  /** True right after a scan in this visit: the profile arrives with a burst. */
  celebrate: boolean;
  onLinked: (username: string | null) => void;
}

function LinkedProfile({
  account,
  celebrate,
}: {
  account: Account;
  celebrate: boolean;
}): React.JSX.Element {
  const avatar = (
    <PlayerAvatar
      username={account.username}
      name={account.personaName}
      className="size-24 animate-pop text-2xl ring-4 ring-background"
    />
  );
  return (
    <div className="flex flex-col items-center gap-5 rounded-tile border border-border bg-card px-6 py-10 text-center shadow-surface">
      <span className="grid size-28 place-items-center rounded-full border border-border">
        {celebrate ? <SuccessBurst>{avatar}</SuccessBurst> : avatar}
      </span>
      <div className="flex flex-col gap-1">
        <p className="text-2xl font-bold">{account.personaName ?? account.username}</p>
        <p className="font-mono text-[13px] text-muted-foreground">{account.username}</p>
      </div>
      <span className="inline-flex items-center gap-1.5 rounded-full bg-secondary px-3 py-1 text-[13px] font-semibold">
        <Check aria-hidden className="size-3.5" strokeWidth={3} /> Linked
      </span>
      <p className="text-[13px] text-muted-foreground">
        Add more accounts later from the dashboard.
      </p>
    </div>
  );
}

export function LinkStep({ account, celebrate, onLinked }: LinkStepProps): React.JSX.Element {
  return (
    <div className="flex flex-col gap-10">
      <StepHeader
        eyebrow="Steam account"
        title={account ? "Account linked." : "Scan to link your first account."}
        lead={
          account
            ? "Presence holds a sign-in token for it. Revoke it from the Steam app whenever you like."
            : "Steam signs Presence in when you approve the code from your phone. The code refreshes on its own."
        }
      />
      {account ? (
        <div className="w-full max-w-md self-center">
          <LinkedProfile account={account} celebrate={celebrate} />
        </div>
      ) : (
        <div className="grid items-center gap-10 md:grid-cols-[auto_auto] md:justify-start md:gap-24">
          <div className="flex flex-col gap-6">
            <ol className="flex flex-col gap-4">
              {SCAN_STEPS.map((text, index) => (
                <li key={text} className="flex items-center gap-4 text-[17px]">
                  <span className="grid size-9 shrink-0 place-items-center rounded-full border border-border text-sm font-bold tabular-nums">
                    {index + 1}
                  </span>
                  {text}
                </li>
              ))}
            </ol>
            <p className="flex items-start gap-2.5 text-[13px] text-muted-foreground">
              <ShieldCheck aria-hidden className="mt-px size-4 shrink-0 text-mint" />
              No password ever: only a QR sign-in can add an account.
            </p>
          </div>
          <div className="justify-self-center rounded-tile border border-border bg-card p-3 shadow-raised">
            <LinkPanel username={null} onLinked={onLinked} />
          </div>
        </div>
      )}
    </div>
  );
}

export function NotifyStep({
  onCountChange,
}: {
  onCountChange: (count: number) => void;
}): React.JSX.Element {
  return (
    <div className="flex flex-col gap-10">
      <StepHeader
        eyebrow="Notifications · optional"
        title="Get notified on Discord, Telegram, Slack…"
        lead="Pick a service and Presence posts when an account needs you, a free game is claimed or a goal is reached."
      />
      <div className="flex flex-col gap-3">
        <IntegrationsPanel onCountChange={onCountChange} />
        <p className="text-[13px] text-muted-foreground">
          Skip it and every notification still shows under the bell in the header.
        </p>
      </div>
    </div>
  );
}

interface PreferenceRowProps {
  id: string;
  icon: React.ReactNode;
  title: string;
  description: string;
  /** null while the current value loads. */
  checked: boolean | null;
  saving: boolean;
  onChange: (checked: boolean) => void;
}

function PreferenceRow({
  id,
  icon,
  title,
  description,
  checked,
  saving,
  onChange,
}: PreferenceRowProps): React.JSX.Element {
  const descriptionId = `${id}-description`;
  return (
    <label
      htmlFor={id}
      className="flex cursor-pointer items-center gap-5 rounded-tile border border-border bg-card p-5 shadow-surface transition-colors duration-base hover:bg-row-hover"
    >
      <span className="grid size-11 shrink-0 place-items-center rounded-full bg-secondary text-foreground [&_svg]:size-5">
        {icon}
      </span>
      <span className="min-w-0 flex-1">
        <span className="block font-semibold">{title}</span>
        <span id={descriptionId} className="mt-0.5 block text-[13px] text-muted-foreground">
          {description}
        </span>
      </span>
      <input
        id={id}
        type="checkbox"
        role="switch"
        className="switch"
        checked={checked ?? false}
        disabled={checked === null}
        aria-busy={saving || undefined}
        aria-describedby={descriptionId}
        onChange={(event) => {
          if (!saving) onChange(event.target.checked);
        }}
      />
    </label>
  );
}

/** Only the settings the backend already has: free-games auto-claim and each account's auto-start. */
export function PreferencesStep({ accounts }: { accounts: Account[] }): React.JSX.Element {
  const [autoClaim, setAutoClaim] = useState<boolean | null>(null);
  const [autoStart, setAutoStart] = useState(() => accounts.every((account) => account.autoStart));
  const [saving, setSaving] = useState<"claim" | "start" | null>(null);

  useEffect(() => {
    let cancelled = false;
    listFreeGames().then(
      (freeGames) => {
        if (!cancelled) setAutoClaim(freeGames.autoClaim);
      },
      (err: unknown) => {
        if (!cancelled) toast(`Free games: ${messageOf(err)}`);
      },
    );
    return (): void => {
      cancelled = true;
    };
  }, []);

  // Both switches flip at once and flip back if the backend refuses.
  async function changeAutoClaim(enabled: boolean): Promise<void> {
    setAutoClaim(enabled);
    setSaving("claim");
    try {
      setAutoClaim((await setFreeGamesAutoClaim(enabled)).autoClaim);
    } catch (err) {
      setAutoClaim(!enabled);
      toast(`Free games: ${messageOf(err)}`);
    } finally {
      setSaving(null);
    }
  }

  async function changeAutoStart(enabled: boolean): Promise<void> {
    setAutoStart(enabled);
    setSaving("start");
    try {
      await Promise.all(
        accounts.map((account) => updateAccount(account.username, { autoStart: enabled })),
      );
    } catch (err) {
      setAutoStart(!enabled);
      toast(`Auto-start: ${messageOf(err)}`);
    } finally {
      setSaving(null);
    }
  }

  return (
    <div className="flex flex-col gap-10">
      <StepHeader
        eyebrow="Preferences"
        title="A few defaults."
        lead="Both apply right away. Change them later from the dashboard and each account's page."
      />
      <div className="flex max-w-2xl flex-col gap-3">
        <PreferenceRow
          id="pref-auto-claim"
          icon={<Gift />}
          title="Claim free games automatically"
          description="When Steam gives a game or DLC away, Presence adds it to every account, running or stopped."
          checked={autoClaim}
          saving={saving === "claim"}
          onChange={(enabled) => void changeAutoClaim(enabled)}
        />
        {accounts.length > 0 && (
          <PreferenceRow
            id="pref-auto-start"
            icon={<Play />}
            title="Start accounts with Presence"
            description="After a restart, every account goes back in-game on its own."
            checked={autoStart}
            saving={saving === "start"}
            onChange={(enabled) => void changeAutoStart(enabled)}
          />
        )}
      </div>
    </div>
  );
}

export function DoneStep(): React.JSX.Element {
  return (
    <div className="flex flex-1 flex-col items-center justify-center gap-10 py-6">
      <SuccessBurst>
        <span className="grid size-24 animate-pop place-items-center rounded-full bg-foreground text-background">
          <DrawnCheck className="size-12" />
        </span>
      </SuccessBurst>
      <StepHeader
        centered
        eyebrow="Setup complete"
        title="You're all set."
        lead="Presence is running. The dashboard shows every account live, and anything that needs you comes first."
      />
    </div>
  );
}
