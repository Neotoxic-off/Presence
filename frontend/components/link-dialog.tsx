"use client";

import Image from "next/image";
import { useEffect, useEffectEvent, useState } from "react";
import { Check, Plus, QrCode, RefreshCw } from "lucide-react";

import { cancelLink, getLink, startLink } from "@/lib/api";
import { linkedText, runLinkSession, type LinkClient, type LinkView } from "@/lib/account-link";
import { linkCountdown, type LinkCountdown } from "@/lib/link-countdown";
import { cn } from "@/lib/utils";
import { Button } from "@/components/ui/button";
import { Dialog } from "@/components/ui/dialog";

const LINK_CLIENT: LinkClient = { start: startLink, poll: getLink, cancel: cancelLink };

const QR_SIZE = 216;
/** The frame's p-2 padding (8px) plus its 1px border, on both sides: the code is never clipped. */
const QR_FRAME_SIZE = QR_SIZE + 2 * (8 + 1);
const CLOCK_TICK_MS = 1000;
/** How long the check mark shows before the dialog closes. */
const LINKED_HOLD_MS = 1200;

function sleep(milliseconds: number): Promise<void> {
  return new Promise((resolve) => {
    setTimeout(resolve, milliseconds);
  });
}

function statusText(view: LinkView): string {
  switch (view.phase) {
    case "starting":
      return "Getting a code from Steam…";
    case "pending":
      return "Waiting for the scan…";
    case "linked":
      return `Linked ${view.username ?? "the account"}.`;
    case "expired":
      return "This code has expired.";
    case "failed":
      return view.error ? `Linking failed: ${view.error}` : "Linking failed.";
  }
}

const RING_RADIUS = 15;
const RING_CIRCUMFERENCE = 2 * Math.PI * RING_RADIUS;

/** A ring that empties as the code nears its expiry; under reduced motion only the time shows. */
function CountdownRing({ countdown }: { countdown: LinkCountdown }): React.JSX.Element {
  return (
    <span
      role="timer"
      aria-label={`The code expires in ${countdown.label}`}
      className="relative grid size-10 shrink-0 place-items-center"
    >
      <svg
        aria-hidden
        viewBox="0 0 36 36"
        className="absolute inset-0 -rotate-90 motion-reduce:hidden"
      >
        <circle
          cx="18"
          cy="18"
          r={RING_RADIUS}
          fill="none"
          strokeWidth="2"
          className="stroke-border"
        />
        <circle
          cx="18"
          cy="18"
          r={RING_RADIUS}
          fill="none"
          strokeWidth="2"
          strokeLinecap="round"
          strokeDasharray={RING_CIRCUMFERENCE}
          strokeDashoffset={RING_CIRCUMFERENCE * (1 - countdown.fractionLeft)}
          className="stroke-foreground transition-[stroke-dashoffset] duration-1000 ease-linear"
        />
      </svg>
      <span aria-hidden className="text-[11px] font-medium tabular-nums">
        {countdown.label}
      </span>
    </span>
  );
}

/** The QR code, a placeholder while there is none, or a check mark once linked. */
function QrFrame({ view }: { view: LinkView }): React.JSX.Element {
  if (view.phase === "linked") {
    return (
      <span className="grid size-20 animate-pop place-items-center rounded-full bg-foreground text-background">
        <Check aria-hidden className="size-10" strokeWidth={2.5} />
      </span>
    );
  }
  if (view.qrImage && view.phase === "pending") {
    return (
      <Image
        unoptimized
        src={view.qrImage}
        alt="QR code to scan with the Steam mobile app"
        width={QR_SIZE}
        height={QR_SIZE}
        className="rounded-sm [image-rendering:pixelated]"
      />
    );
  }
  return (
    <QrCode
      aria-hidden
      className={cn(
        "size-16 text-muted-foreground",
        view.phase === "starting" && "motion-safe:animate-pulse",
      )}
    />
  );
}

/** When the code went on screen and the last clock tick, for the countdown ring. */
interface Clock {
  shownAt: number;
  now: number;
}

interface LinkSessionProps {
  username: string | null;
  onLinked: (username: string | null) => void;
  onRetry: () => void;
}

/** One sign-in attempt; the parent remounts it (key) for a new code. */
function LinkSession({ username, onLinked, onRetry }: LinkSessionProps): React.JSX.Element {
  const [view, setView] = useState<LinkView>({
    phase: "starting",
    qrImage: null,
    username,
    error: null,
    expiresAt: null,
  });
  const [clock, setClock] = useState<Clock | null>(null);

  const handleChange = useEffectEvent((next: LinkView): void => {
    setView(next);
    if (next.phase === "pending") {
      setClock((current) => current ?? { shownAt: Date.now(), now: Date.now() });
    }
  });
  const handleLinked = useEffectEvent((): void => {
    onLinked(view.username ?? username);
  });

  useEffect(() => {
    const controller = new AbortController();
    void runLinkSession({
      username,
      client: LINK_CLIENT,
      signal: controller.signal,
      wait: sleep,
      onChange: (next) => {
        handleChange(next);
      },
    });
    return (): void => {
      controller.abort();
    };
  }, [username]);

  const waiting = view.phase === "pending";
  useEffect(() => {
    if (!waiting) return;
    const timer = setInterval(() => {
      setClock((current) => current && { ...current, now: Date.now() });
    }, CLOCK_TICK_MS);
    return (): void => {
      clearInterval(timer);
    };
  }, [waiting]);

  // The check mark stays a moment before the dialog hands over.
  const linked = view.phase === "linked";
  useEffect(() => {
    if (!linked) return;
    const timer = setTimeout(() => {
      handleLinked();
    }, LINKED_HOLD_MS);
    return (): void => {
      clearTimeout(timer);
    };
  }, [linked]);

  const settled = view.phase === "expired" || view.phase === "failed";
  const countdown =
    waiting && clock && view.expiresAt
      ? linkCountdown(view.expiresAt, clock.shownAt, clock.now)
      : null;

  return (
    <div className="flex flex-col items-center gap-3 p-4">
      <div
        className="grid place-items-center rounded-md border border-border bg-secondary p-2"
        style={{ width: QR_FRAME_SIZE, height: QR_FRAME_SIZE }}
      >
        <QrFrame view={view} />
      </div>
      <div className="flex min-h-10 items-center gap-3">
        {countdown && <CountdownRing countdown={countdown} />}
        <p
          role="status"
          className={cn(
            "text-[13px]",
            view.phase === "failed"
              ? "text-destructive"
              : view.phase === "linked"
                ? "font-medium text-foreground"
                : "text-muted-foreground",
          )}
        >
          {statusText(view)}
        </p>
      </div>
      {settled && (
        <Button size="sm" onClick={onRetry}>
          <RefreshCw /> New code
        </Button>
      )}
    </div>
  );
}

interface LinkDialogProps {
  /** null adds new accounts, one after the other; a username re-links that one. */
  username: string | null;
  onClose: () => void;
  /** The account Steam signed in last, or null if the backend did not name it. */
  onLinked: (username: string | null) => void;
}

/** The QR code, its countdown and status, with a fresh code on retry: the dialog's body, also used by the setup wizard. */
export function LinkPanel({
  username,
  onLinked,
}: Pick<LinkDialogProps, "username" | "onLinked">): React.JSX.Element {
  const [attempt, setAttempt] = useState(0);
  return (
    <LinkSession
      key={attempt}
      username={username}
      onLinked={onLinked}
      onRetry={() => {
        setAttempt((value) => value + 1);
      }}
    />
  );
}

/** After an added account: offer the next one without closing the dialog. */
function LinkedPanel({
  linked,
  onAnother,
  onDone,
}: {
  linked: readonly string[];
  onAnother: () => void;
  onDone: () => void;
}): React.JSX.Element {
  return (
    <div className="flex animate-rise flex-col items-center gap-4 p-4">
      <span className="grid size-20 place-items-center rounded-full bg-foreground text-background">
        <Check aria-hidden className="size-10" strokeWidth={2.5} />
      </span>
      <p role="status" className="text-center text-[13px] font-medium">
        {linkedText(linked)}
      </p>
      <div className="flex gap-2">
        <Button size="sm" variant="outline" onClick={onAnother}>
          <Plus /> Link another
        </Button>
        <Button size="sm" variant="primary" onClick={onDone}>
          Done
        </Button>
      </div>
    </div>
  );
}

/** Adds or re-links accounts by scanning a QR code with the Steam mobile app. */
export function LinkDialog({ username, onClose, onLinked }: LinkDialogProps): React.JSX.Element {
  // Each round is a fresh QR session; "Link another" starts the next one.
  const [round, setRound] = useState(0);
  const [linked, setLinked] = useState<string[]>([]);
  const [showLinked, setShowLinked] = useState(false);

  function handleLinked(name: string | null): void {
    // A re-link hands over at once; a new account leaves room for the next one.
    if (username !== null) {
      onLinked(name);
      return;
    }
    // The same account scanned twice is listed once.
    if (name !== null)
      setLinked((current) => (current.includes(name) ? current : [...current, name]));
    setShowLinked(true);
  }

  return (
    <Dialog
      title={username ? `Re-link ${username}` : "Add account"}
      description={
        username
          ? "Scan with the Steam app signed in to this same account"
          : "Open the Steam app → Steam Guard → scan"
      }
      onClose={onClose}
    >
      {showLinked ? (
        <LinkedPanel
          linked={linked}
          onAnother={() => {
            setShowLinked(false);
            setRound((value) => value + 1);
          }}
          onDone={() => {
            onLinked(linked.at(-1) ?? null);
          }}
        />
      ) : (
        <LinkPanel key={round} username={username} onLinked={handleLinked} />
      )}
    </Dialog>
  );
}
