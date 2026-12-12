"use client";

import Image from "next/image";
import { useEffect, useEffectEvent, useState } from "react";
import { QrCode, RefreshCw } from "lucide-react";

import { cancelLink, getLink, startLink } from "@/lib/api";
import { runLinkSession, type LinkClient, type LinkView } from "@/lib/account-link";
import { cn } from "@/lib/utils";
import { Button } from "@/components/ui/button";
import { Dialog } from "@/components/ui/dialog";

const LINK_CLIENT: LinkClient = { start: startLink, poll: getLink, cancel: cancelLink };

const QR_SIZE = 216;
/** The frame's p-2 padding (8px) plus its 1px border, on both sides: the code is never clipped. */
const QR_FRAME_SIZE = QR_SIZE + 2 * (8 + 1);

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
  });

  const handleChange = useEffectEvent((next: LinkView): void => {
    setView(next);
    if (next.phase === "linked") onLinked(next.username ?? username);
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

  const settled = view.phase === "expired" || view.phase === "failed";

  return (
    <div className="flex flex-col items-center gap-3 p-4">
      <div
        className="grid place-items-center rounded-md border border-border bg-secondary p-2"
        style={{ width: QR_FRAME_SIZE, height: QR_FRAME_SIZE }}
      >
        {view.qrImage && view.phase === "pending" ? (
          <Image
            unoptimized
            src={view.qrImage}
            alt="QR code to scan with the Steam mobile app"
            width={QR_SIZE}
            height={QR_SIZE}
            className="rounded-sm [image-rendering:pixelated]"
          />
        ) : (
          <QrCode
            aria-hidden
            className={cn(
              "size-16 text-muted-foreground",
              view.phase === "starting" && "motion-safe:animate-pulse",
            )}
          />
        )}
      </div>
      <p
        role="status"
        className={cn(
          "text-[13px]",
          view.phase === "failed" ? "text-destructive" : "text-muted-foreground",
        )}
      >
        {statusText(view)}
      </p>
      {settled && (
        <Button size="sm" onClick={onRetry}>
          <RefreshCw /> New code
        </Button>
      )}
    </div>
  );
}

interface LinkDialogProps {
  /** null adds a new account; a username re-links that one. */
  username: string | null;
  onClose: () => void;
  /** The account Steam signed in, or null if the backend did not name it. */
  onLinked: (username: string | null) => void;
}

/** Adds or re-links an account by scanning a QR code with the Steam mobile app. */
export function LinkDialog({ username, onClose, onLinked }: LinkDialogProps): React.JSX.Element {
  const [attempt, setAttempt] = useState(0);

  return (
    <Dialog
      title={username ? `Re-link ${username}` : "Add account"}
      description="Open the Steam app → Steam Guard → scan"
      onClose={onClose}
    >
      <LinkSession
        key={attempt}
        username={username}
        onLinked={onLinked}
        onRetry={() => {
          setAttempt((value) => value + 1);
        }}
      />
    </Dialog>
  );
}
