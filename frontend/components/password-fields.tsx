"use client";

import { MAX_PASSWORD_LENGTH, MIN_PASSWORD_LENGTH, passwordStrength } from "@/lib/users";
import { cn } from "@/lib/utils";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";

const STRENGTH_TEXT = {
  weak: `At least ${String(MIN_PASSWORD_LENGTH)} characters`,
  fair: "Fair: a few more words make it strong",
  strong: "Strong",
} as const;

const FILLED_SEGMENTS = { weak: 1, fair: 2, strong: 3 } as const;

interface PasswordFieldsProps {
  idPrefix: string;
  password: string;
  confirmation: string;
  onPasswordChange: (value: string) => void;
  onConfirmationChange: (value: string) => void;
  label?: string;
}

/** A new password with its confirmation and a length-based strength hint (no composition rules, per NIST). */
export function PasswordFields({
  idPrefix,
  password,
  confirmation,
  onPasswordChange,
  onConfirmationChange,
  label = "Password",
}: PasswordFieldsProps): React.JSX.Element {
  const strength = passwordStrength(password);
  const filled = password === "" ? 0 : FILLED_SEGMENTS[strength];
  const mismatch = confirmation !== "" && confirmation !== password;

  return (
    <>
      <div className="space-y-2">
        <Label htmlFor={`${idPrefix}-password`}>{label}</Label>
        <Input
          id={`${idPrefix}-password`}
          type="password"
          autoComplete="new-password"
          minLength={MIN_PASSWORD_LENGTH}
          maxLength={MAX_PASSWORD_LENGTH}
          aria-describedby={`${idPrefix}-strength`}
          value={password}
          onChange={(event) => {
            onPasswordChange(event.target.value);
          }}
          required
        />
        <div aria-hidden className="flex gap-1">
          {[1, 2, 3].map((segment) => (
            <span
              key={segment}
              className={cn(
                "h-1 flex-1 rounded-full transition-colors duration-base ease-out-expo",
                segment <= filled ? "bg-foreground" : "bg-secondary",
              )}
            />
          ))}
        </div>
        <p
          id={`${idPrefix}-strength`}
          aria-live="polite"
          className="text-[13px] text-muted-foreground"
        >
          {STRENGTH_TEXT[strength]}
        </p>
      </div>
      <div className="flex flex-col gap-3">
        <Label htmlFor={`${idPrefix}-confirm`}>Confirm the password</Label>
        <Input
          id={`${idPrefix}-confirm`}
          type="password"
          autoComplete="new-password"
          maxLength={MAX_PASSWORD_LENGTH}
          aria-invalid={mismatch}
          aria-describedby={mismatch ? `${idPrefix}-mismatch` : undefined}
          value={confirmation}
          onChange={(event) => {
            onConfirmationChange(event.target.value);
          }}
          required
        />
        {mismatch && (
          <p id={`${idPrefix}-mismatch`} className="text-[13px] text-destructive">
            The two passwords differ
          </p>
        )}
      </div>
    </>
  );
}
