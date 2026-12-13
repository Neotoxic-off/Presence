"use client";

import { useState } from "react";
import { Trash2 } from "lucide-react";

import { Button } from "@/components/ui/button";
import { Dialog } from "@/components/ui/dialog";

interface RemoveButtonProps {
  /** The button's accessible name, e.g. "Delete Discord". */
  readonly label: string;
  /** The question the dialog asks, e.g. "Delete Discord?". */
  readonly question: string;
  /** What happens once confirmed, in one sentence. */
  readonly consequence: string;
  /** The confirming button's word: "Delete", "Revoke", "Remove". */
  readonly action: string;
  readonly pending?: boolean;
  readonly disabled?: boolean;
  /** Hover text instead of the action word, e.g. why it is disabled. */
  readonly hint?: string | undefined;
  readonly onConfirm: () => void;
}

/** A row's delete, revoke or remove: a quiet trash icon that asks in a dialog first. */
export function RemoveButton({
  label,
  question,
  consequence,
  action,
  pending = false,
  disabled,
  hint,
  onConfirm,
}: RemoveButtonProps): React.JSX.Element {
  const [asking, setAsking] = useState(false);

  return (
    <>
      <Button
        size="icon"
        variant="remove"
        aria-label={label}
        title={hint ?? action}
        pending={pending}
        disabled={disabled}
        onClick={() => {
          setAsking(true);
        }}
      >
        {!pending && <Trash2 aria-hidden />}
      </Button>
      {asking && (
        <Dialog
          title={question}
          description={consequence}
          onClose={() => {
            setAsking(false);
          }}
        >
          <div className="flex justify-end gap-2 px-5 py-4">
            <Button
              variant="outline"
              onClick={() => {
                setAsking(false);
              }}
            >
              Cancel
            </Button>
            <Button
              variant="destructive"
              onClick={() => {
                setAsking(false);
                onConfirm();
              }}
            >
              {action}
            </Button>
          </div>
        </Dialog>
      )}
    </>
  );
}
