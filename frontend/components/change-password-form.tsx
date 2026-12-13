"use client";

import { useState } from "react";

import { changePassword } from "@/lib/api";
import { MAX_PASSWORD_LENGTH, passwordProblem } from "@/lib/users";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { PasswordFields } from "@/components/password-fields";

function messageOf(err: unknown): string {
  return err instanceof Error ? err.message : "Request failed";
}

/** The own password change: needs the current one; this session stays, the others end. */
export function ChangePasswordForm({ onChanged }: { onChanged: () => void }): React.JSX.Element {
  const [current, setCurrent] = useState("");
  const [password, setPassword] = useState("");
  const [confirmation, setConfirmation] = useState("");
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  async function handleSubmit(event: React.SubmitEvent<HTMLFormElement>): Promise<void> {
    event.preventDefault();
    const problem = passwordProblem(password, confirmation);
    if (problem !== null) {
      setError(problem);
      return;
    }
    setBusy(true);
    setError(null);
    try {
      await changePassword(current, password);
      onChanged();
    } catch (err) {
      setError(messageOf(err));
      setBusy(false);
    }
  }

  return (
    <form
      onSubmit={(event) => {
        void handleSubmit(event);
      }}
      className="space-y-5"
    >
      <div className="space-y-2">
        <Label htmlFor="current-password">Current password</Label>
        <Input
          id="current-password"
          type="password"
          autoComplete="current-password"
          maxLength={MAX_PASSWORD_LENGTH}
          value={current}
          onChange={(event) => {
            setCurrent(event.target.value);
          }}
          required
        />
      </div>
      <PasswordFields
        idPrefix="new"
        label="New password"
        password={password}
        confirmation={confirmation}
        onPasswordChange={setPassword}
        onConfirmationChange={setConfirmation}
      />
      <Button type="submit" variant="primary" className="w-full" pending={busy}>
        Change password
      </Button>
      {error && (
        <p role="alert" className="text-[13px] text-destructive">
          {error}
        </p>
      )}
    </form>
  );
}
