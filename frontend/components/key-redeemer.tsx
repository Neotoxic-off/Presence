"use client";

import { useState } from "react";
import { KeyRound } from "lucide-react";

import {
  MAX_KEYS,
  outcomeLabel,
  outcomeTone,
  previewKeys,
  redeemKeys,
  redeemSummary,
  type KeyRedeemReport,
} from "@/lib/activity";
import { toast } from "@/lib/toast";
import { cn } from "@/lib/utils";
import { Button } from "@/components/ui/button";
import { Card, CardContent } from "@/components/ui/card";
import { RelativeTime } from "@/components/ui/relative-time";

const TONE_CLASS = {
  success: "bg-success/15 text-success",
  warning: "bg-warning/15 text-warning",
  muted: "bg-secondary text-muted-foreground",
} as const;

/**
 * Pastes CD keys and activates them on this account, one at a time. The
 * backend stops after 3 failed keys in a row and pauses the account for an
 * hour, so Steam never locks it out; keys come back masked.
 */
export function KeyRedeemer({
  username,
  live,
}: {
  username: string;
  live: boolean;
}): React.JSX.Element {
  const [text, setText] = useState("");
  const [pending, setPending] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [report, setReport] = useState<KeyRedeemReport | null>(null);
  const preview = previewKeys(text);
  const ready = live && preview.keys > 0 && preview.error === null;

  async function activate(): Promise<void> {
    setPending(true);
    setError(null);
    try {
      const result = await redeemKeys(username, text);
      setReport(result);
      setText("");
      toast(redeemSummary(result.results));
    } catch (err) {
      setError(err instanceof Error ? err.message : "Could not activate the keys");
    } finally {
      setPending(false);
    }
  }

  return (
    <Card>
      <CardContent className="space-y-3 p-4 sm:p-5">
        <div>
          <label htmlFor="cdKeys" className="flex items-center gap-1.5 text-sm font-semibold">
            <KeyRound className="size-3.5" aria-hidden /> Activate keys
          </label>
          <p id="cdKeysHint" className="mt-1 text-[13px] text-muted-foreground">
            {live
              ? `Up to ${MAX_KEYS} Steam keys, one per line. Stops after 3 failed keys in a row and pauses for an hour, so Steam never locks the account.`
              : "Start the account to activate keys on it."}
          </p>
        </div>

        <textarea
          id="cdKeys"
          value={text}
          rows={3}
          spellCheck={false}
          autoComplete="off"
          disabled={!live || pending}
          aria-describedby="cdKeysHint cdKeysPreview"
          aria-invalid={preview.error !== null}
          placeholder={"XXXXX-XXXXX-XXXXX\nXXXXX-XXXXX-XXXXX"}
          onChange={(event) => {
            setText(event.target.value);
          }}
          className="flex w-full rounded-md border border-input bg-background px-3 py-2 font-mono text-sm uppercase transition-colors placeholder:text-muted-foreground/50 placeholder:normal-case hover:border-meter disabled:opacity-50"
        />

        <div className="flex flex-wrap items-center justify-between gap-3">
          <p
            id="cdKeysPreview"
            aria-live="polite"
            className={cn(
              "text-[13px] tabular-nums",
              preview.error ? "font-medium text-warning" : "text-muted-foreground",
            )}
          >
            {preview.error ??
              (preview.keys === 0
                ? "Nothing pasted yet"
                : `${preview.keys} key${preview.keys === 1 ? "" : "s"} ready`)}
          </p>
          <Button
            disabled={!ready}
            pending={pending}
            onClick={() => {
              void activate();
            }}
          >
            Activate
          </Button>
        </div>

        {error && (
          <p role="alert" className="text-[13px] text-destructive">
            {error}
          </p>
        )}

        {report && (
          <div className="animate-rise space-y-2 border-t border-divider pt-3">
            <ul aria-label="Activation results" className="space-y-1.5">
              {report.results.map((result) => (
                <li
                  key={result.key}
                  className="flex flex-wrap items-baseline gap-x-3 gap-y-0.5 text-[13px]"
                >
                  <span className="font-mono text-muted-foreground">{result.key}</span>
                  <span
                    className={cn(
                      "rounded-full px-2 py-px text-[11px] font-medium",
                      TONE_CLASS[outcomeTone(result.outcome)],
                    )}
                  >
                    {outcomeLabel(result.outcome)}
                  </span>
                  {result.items.length > 0 && (
                    <span className="min-w-0 truncate">{result.items.join(", ")}</span>
                  )}
                  {result.detail && <span className="text-muted-foreground">{result.detail}</span>}
                </li>
              ))}
            </ul>
            {report.cooldownUntil && (
              <p className="text-[13px] font-medium text-warning">
                Paused after too many failed keys; resumes{" "}
                <RelativeTime iso={report.cooldownUntil} now={new Date()} />.
              </p>
            )}
          </div>
        )}
      </CardContent>
    </Card>
  );
}
