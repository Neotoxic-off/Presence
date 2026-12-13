"use client";

import { useRef } from "react";
import { Copy } from "lucide-react";

import { copyText } from "@/lib/clipboard";
import { toast } from "@/lib/toast";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";

/**
 * A secret shown once, in a read-only field with a Copy button. Where the
 * browser has no clipboard (plain HTTP), Copy selects the field instead.
 */
export function SecretField({ label, value }: { label: string; value: string }): React.JSX.Element {
  const field = useRef<HTMLInputElement>(null);

  return (
    <div className="flex items-center gap-2 p-5">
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
          void copyText(value, clipboard).then((copied) => {
            if (copied) {
              toast("Copied.");
              return;
            }
            field.current?.focus();
            field.current?.select();
            toast("Selected: press Ctrl+C to copy.");
          });
        }}
      >
        <Copy aria-hidden /> Copy
      </Button>
    </div>
  );
}
