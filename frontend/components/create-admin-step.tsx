"use client";

import { useState } from "react";
import { KeyRound } from "lucide-react";

import { passwordProblem, usernameProblem } from "@/lib/users";
import { Button } from "@/components/ui/button";
import { Card, CardContent } from "@/components/ui/card";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { PasswordFields } from "@/components/password-fields";
import { StepHeader } from "@/components/setup-steps";

function errorOf(body: unknown): string {
  return typeof body === "object" &&
    body !== null &&
    "error" in body &&
    typeof body.error === "string"
    ? body.error
    : "Could not create the admin";
}

/**
 * The wizard's first step on a new instance: creates the first admin with the
 * one-time setup code the backend writes to its logs, and signs them in.
 */
export function CreateAdminStep({ onCreated }: { onCreated: () => void }): React.JSX.Element {
  const [code, setCode] = useState("");
  const [username, setUsername] = useState("");
  const [password, setPassword] = useState("");
  const [confirmation, setConfirmation] = useState("");
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  async function handleSubmit(event: React.SubmitEvent<HTMLFormElement>): Promise<void> {
    event.preventDefault();
    const problem = usernameProblem(username) ?? passwordProblem(password, confirmation);
    if (problem !== null) {
      setError(problem);
      return;
    }
    setBusy(true);
    setError(null);
    try {
      const response = await fetch("/auth/bootstrap", {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ code: code.trim(), username, password }),
      });
      if (response.ok) {
        onCreated();
        return;
      }
      setError(errorOf(await response.json().catch(() => null)));
    } catch {
      setError("Could not reach Presence");
    }
    setBusy(false);
  }

  return (
    <div className="flex flex-col gap-8">
      <StepHeader
        eyebrow="First run"
        title="Create the admin account"
        lead="This account manages everything, including the other users. Copy the setup code from the Presence logs: it proves you run this server."
      />
      <Card className="max-w-md rounded-tile">
        <CardContent className="p-7">
          <form
            onSubmit={(event) => {
              void handleSubmit(event);
            }}
            className="space-y-5"
          >
            <div className="space-y-2">
              <Label htmlFor="bootstrap-code">Setup code</Label>
              <Input
                id="bootstrap-code"
                autoComplete="one-time-code"
                spellCheck={false}
                className="font-mono tracking-wider"
                aria-describedby="bootstrap-code-hint"
                value={code}
                onChange={(event) => {
                  setCode(event.target.value);
                }}
                required
              />
              <p id="bootstrap-code-hint" className="text-[13px] text-muted-foreground">
                In the container logs (
                <code className="font-mono text-xs text-foreground">
                  docker compose logs presence
                </code>
                ), inside the banner &ldquo;No Presence user exists yet&rdquo;. A restart issues a
                new one.
              </p>
            </div>
            <div className="space-y-2">
              <Label htmlFor="bootstrap-username">Username</Label>
              <Input
                id="bootstrap-username"
                autoComplete="username"
                spellCheck={false}
                value={username}
                onChange={(event) => {
                  setUsername(event.target.value);
                }}
                required
              />
            </div>
            <PasswordFields
              idPrefix="bootstrap"
              password={password}
              confirmation={confirmation}
              onPasswordChange={setPassword}
              onConfirmationChange={setConfirmation}
            />
            <Button type="submit" variant="primary" className="h-11 w-full" pending={busy}>
              {!busy && <KeyRound aria-hidden />} Create the admin and continue
            </Button>
            {error && (
              <p role="alert" className="text-[13px] text-destructive">
                {error}
              </p>
            )}
          </form>
        </CardContent>
      </Card>
    </div>
  );
}
