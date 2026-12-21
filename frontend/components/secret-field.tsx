"use client";

import { useRef, useState } from "react";
import { Check, Copy } from "lucide-react";

import { copyText } from "@/lib/clipboard";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";

type CopyStatus = "idle" | "copied" | "manual";

/**
 * A secret shown once, in a read-only field with a Copy button. Where the
 * browser has no clipboard (plain HTTP), Copy copies the selected field
 * instead. The result shows on the button, not in a toast: this field sits in
 * a modal dialog, which covers the toasts.
 */
export function SecretField({ label, value }: { label: string; value: string }): React.JSX.Element {
  const field = useRef<HTMLInputElement>(null);
  const [status, setStatus] = useState<CopyStatus>("idle");

  function copySelection(): boolean {
    field.current?.focus();
    field.current?.select();
    // eslint-disable-next-line @typescript-eslint/no-deprecated -- the only copy without HTTPS (plain HTTP on the LAN); owner approved 2026-12-20
    return document.execCommand("copy");
  }

  return (
    <div className="space-y-2 p-5">
      <div className="flex items-center gap-2">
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
          {status === "copied" ? "Copied" : "Copy"}
        </Button>
      </div>
      <p aria-live="polite" className="text-[13px] text-muted-foreground">
        {status === "manual" && "Selected: press Ctrl+C to copy."}
      </p>
    </div>
  );
}
