"use client";

import { useRef, useState } from "react";
import { Check, Copy } from "lucide-react";

import { copyText } from "@/lib/clipboard";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";

type CopyStatus = "idle" | "copied" | "manual";

interface SecretFieldProps {
  readonly label: string;
  readonly value: string;
  /** Shows a multi-line value in a text area of this many rows. */
  readonly rows?: number;
  readonly copyLabel?: string;
}

/**
 * A secret shown once, in a read-only field with a Copy button. Where the
 * browser has no clipboard (plain HTTP), Copy copies the selected field
 * instead. The result shows on the button, not in a toast: this field sits in
 * a modal dialog, which covers the toasts.
 */
export function SecretField({
  label,
  value,
  rows,
  copyLabel = "Copy",
}: SecretFieldProps): React.JSX.Element {
  const field = useRef<HTMLInputElement>(null);
  const area = useRef<HTMLTextAreaElement>(null);
  const [status, setStatus] = useState<CopyStatus>("idle");

  function copySelection(): boolean {
    const target = field.current ?? area.current;
    target?.focus();
    target?.select();
    // eslint-disable-next-line @typescript-eslint/no-deprecated -- the only copy without HTTPS (plain HTTP on the LAN); owner approved 2026-12-20
    return document.execCommand("copy");
  }

  return (
    <div className="space-y-2 p-5">
      <div className="flex items-start gap-2">
        {rows === undefined ? (
          <Input
            ref={field}
            readOnly
            aria-label={label}
            value={value}
            spellCheck={false}
            className="min-w-0 flex-1 font-mono tracking-wider"
            onFocus={(event) => {
              event.target.select();
            }}
          />
        ) : (
          <textarea
            ref={area}
            readOnly
            aria-label={label}
            value={value}
            rows={rows}
            spellCheck={false}
            className="min-w-0 flex-1 resize-none rounded-md border border-input bg-background px-3 py-2 font-mono text-sm text-foreground"
            onFocus={(event) => {
              event.target.select();
            }}
          />
        )}
        <Button
          variant="outline"
          onClick={() => {
            // Undefined outside a secure context, whatever the DOM types claim.
            const clipboard = navigator.clipboard as Clipboard | undefined;
            void copyText(value, clipboard, copySelection).then((copied) => {
              setStatus(copied ? "copied" : "manual");
            });
          }}
        >
          {status === "copied" ? <Check aria-hidden /> : <Copy aria-hidden />}
          {status === "copied" ? "Copied" : copyLabel}
        </Button>
      </div>
      <p aria-live="polite" className="text-[13px] text-muted-foreground">
        {status === "manual" && "Selected: press Ctrl+C to copy."}
      </p>
    </div>
  );
}
