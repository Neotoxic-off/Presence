"use client";

import { useRouter } from "next/navigation";
import { useEffect, useState } from "react";

import { isBootstrapNeeded } from "@/lib/api";
import { MAX_PASSWORD_LENGTH } from "@/lib/users";
import { Button } from "@/components/ui/button";
import { Card, CardContent } from "@/components/ui/card";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { PasswordInput } from "@/components/password-input";
import { LogoMark } from "@/components/site-header";

export default function LoginPage(): React.JSX.Element {
  const router = useRouter();
  const [username, setUsername] = useState("");
  const [password, setPassword] = useState("");
  const [error, setError] = useState<string | null>(null);
  const [loading, setLoading] = useState(false);

  // No user yet: nobody can sign in, so the wizard creates the first admin.
  useEffect(() => {
    isBootstrapNeeded().then(
      (needed) => {
        if (needed) router.replace("/setup");
      },
      () => {
        // The form stays: signing in reports the backend's own error.
      },
    );
  }, [router]);

  async function handleSubmit(event: React.SubmitEvent<HTMLFormElement>): Promise<void> {
    event.preventDefault();
    setLoading(true);
    setError(null);

    try {
      const response = await fetch("/auth/login", {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ username, password }),
      });

      if (response.ok) {
        router.replace("/");
        router.refresh();
        return;
      }

      const body = (await response.json().catch(() => ({}))) as {
        error?: string;
      };
      setError(body.error ?? "Sign-in failed");
    } catch {
      setError("Sign-in failed");
    }
    setLoading(false);
  }

  return (
    <main className="flex min-h-dvh items-center justify-center px-6">
      <div className="w-full max-w-sm space-y-8">
        <h1 className="flex flex-col items-center justify-center gap-4 text-[40px] leading-none font-extrabold tracking-[-0.02em]">
          <LogoMark className="size-16" />
          Presence
        </h1>

        <Card className="rounded-tile">
          <CardContent className="p-7">
            <form
              onSubmit={(event) => {
                void handleSubmit(event);
              }}
              className="space-y-5"
            >
              <div className="space-y-2">
                <Label htmlFor="username">Username</Label>
                <Input
                  id="username"
                  autoComplete="username"
                  spellCheck={false}
                  value={username}
                  onChange={(event) => {
                    setUsername(event.target.value);
                  }}
                  required
                />
              </div>
              <div className="space-y-2">
                <Label htmlFor="password">Password</Label>
                <PasswordInput
                  id="password"
                  autoComplete="current-password"
                  maxLength={MAX_PASSWORD_LENGTH}
                  value={password}
                  onChange={(event) => {
                    setPassword(event.target.value);
                  }}
                  required
                />
              </div>

              <Button type="submit" variant="primary" className="w-full" pending={loading}>
                {loading ? "Signing in…" : "Sign in"}
              </Button>

              {error && (
                <p role="alert" className="text-[13px] text-destructive">
                  {error}
                </p>
              )}
            </form>
          </CardContent>
        </Card>

        <p className="text-center text-[13px] text-muted-foreground">
          Forgot the password? Ask an admin to reset it, or set{" "}
          <code className="font-mono text-xs text-foreground">RESET_ADMIN_PASSWORD</code> on the
          server.
        </p>
      </div>
    </main>
  );
}
