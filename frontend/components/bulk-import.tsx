"use client";

import { useRef, useState } from "react";
import { Upload } from "lucide-react";

import { importAccounts, type ImportOutcome } from "@/lib/api";
import { Button } from "@/components/ui/button";
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from "@/components/ui/card";

const PLACEHOLDER = `farmer_one,hunter2,c2hhcmVkX3NlY3JldA==
farmer_two,another-password

…or paste one or several maFiles:
{"account_name": "farmer_three", "shared_secret": "…"}`;

function Results({ results }: { results: ImportOutcome[] }): React.JSX.Element {
  return (
    <ul className="max-h-40 space-y-1 overflow-y-auto text-xs">
      {results.map((outcome) => (
        <li key={outcome.username} className="flex items-baseline gap-2">
          <span className={outcome.status === "created" ? "text-success" : "text-muted-foreground"}>
            {outcome.status === "created" ? "✓" : "•"}
          </span>
          <span className="font-medium">{outcome.username}</span>
          <span className="text-muted-foreground">
            {outcome.status}
            {outcome.detail ? ` — ${outcome.detail}` : ""}
          </span>
        </li>
      ))}
    </ul>
  );
}

/**
 * Creates many accounts at once from pasted CSV lines and/or maFiles. Games are
 * still picked afterwards, like the one-by-one flow — this only covers the
 * credentials, which is the tedious part.
 */
export function BulkImport({ onError }: { onError: (message: string) => void }): React.JSX.Element {
  const [text, setText] = useState("");
  const [autoStart, setAutoStart] = useState(false);
  const [busy, setBusy] = useState(false);
  const [results, setResults] = useState<ImportOutcome[] | null>(null);
  const fileInput = useRef<HTMLInputElement>(null);

  async function readFiles(files: FileList): Promise<void> {
    const contents = await Promise.all([...files].map((file) => file.text()));
    setText((current) => [current, ...contents].filter(Boolean).join("\n"));
  }

  async function run(): Promise<void> {
    setBusy(true);
    setResults(null);
    try {
      const response = await importAccounts(text, autoStart);
      setResults(response.results);
      if (response.created > 0) {
        setText("");
      }
    } catch (err) {
      onError(err instanceof Error ? err.message : "Request failed");
    } finally {
      setBusy(false);
    }
  }

  return (
    <Card className="rise-in">
      <CardHeader>
        <CardTitle className="text-[11px] font-semibold uppercase tracking-[0.25em] text-muted-foreground">
          Bulk import
        </CardTitle>
        <CardDescription>
          One account per line as <code>username,password,shared_secret</code>, or maFiles pasted
          as-is. A maFile and a CSV line for the same account are merged.
        </CardDescription>
      </CardHeader>
      <CardContent className="space-y-3">
        <textarea
          value={text}
          onChange={(event) => {
            setText(event.target.value);
          }}
          placeholder={PLACEHOLDER}
          rows={6}
          spellCheck={false}
          className="flex w-full rounded-md border border-input bg-background px-3 py-2 font-mono text-xs shadow-sm transition-colors placeholder:text-muted-foreground focus-visible:outline-none focus-visible:ring-1 focus-visible:ring-ring"
        />

        <div className="flex flex-wrap items-center gap-3">
          <input
            ref={fileInput}
            type="file"
            multiple
            accept=".maFile,.json,.csv,.txt"
            className="hidden"
            onChange={(event) => {
              if (event.target.files) void readFiles(event.target.files);
              event.target.value = "";
            }}
          />
          <Button
            type="button"
            variant="outline"
            size="sm"
            onClick={() => fileInput.current?.click()}
          >
            <Upload /> Add files
          </Button>
          <label className="flex items-center gap-2 text-xs text-muted-foreground">
            <input
              type="checkbox"
              checked={autoStart}
              onChange={(event) => {
                setAutoStart(event.target.checked);
              }}
            />
            Auto-start once a game is set
          </label>
          <Button
            className="ml-auto"
            size="sm"
            disabled={busy || text.trim().length === 0}
            onClick={() => void run()}
          >
            {busy ? "Importing…" : "Import"}
          </Button>
        </div>

        {results &&
          (results.length > 0 ? (
            <Results results={results} />
          ) : (
            <p className="text-xs text-muted-foreground">Nothing to import.</p>
          ))}
      </CardContent>
    </Card>
  );
}
