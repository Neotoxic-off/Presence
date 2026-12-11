"use client";

import { useRouter } from "next/navigation";
import { useState } from "react";

import { Button } from "@/components/ui/button";
import { Card, CardContent } from "@/components/ui/card";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";

export default function LoginPage(): React.JSX.Element {
  const router = useRouter();
  const [key, setKey] = useState("");
  const [error, setError] = useState<string | null>(null);
  const [loading, setLoading] = useState(false);

  async function handleSubmit(event: React.SubmitEvent<HTMLFormElement>): Promise<void> {
    event.preventDefault();
    setLoading(true);
    setError(null);

    try {
      const response = await fetch("/auth/login", {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ key }),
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
        <div className="flex items-center justify-center gap-3">
          <span className="glow-dot size-2 rounded-full bg-primary" aria-hidden />
          <span className="text-sm font-semibold uppercase tracking-[0.35em]">Presence</span>
        </div>

        <Card>
          <CardContent className="p-6">
            <form
              onSubmit={(event) => {
                void handleSubmit(event);
              }}
              className="space-y-5"
            >
              <div className="space-y-2">
                <Label
                  htmlFor="admin-key"
                  className="text-[11px] font-medium uppercase tracking-[0.18em]"
                >
                  Admin key
                </Label>
                <Input
                  id="admin-key"
                  type="password"
                  value={key}
                  onChange={(event) => {
                    setKey(event.target.value);
                  }}
                  placeholder="enter the admin key"
                  required
                />
              </div>

              <Button type="submit" className="w-full" disabled={loading}>
                {loading ? "Signing in…" : "Sign in"}
              </Button>

              {error && <p className="text-sm text-destructive">{error}</p>}
            </form>
          </CardContent>
        </Card>

        <p className="text-center text-xs text-muted-foreground">
          The admin key is set with the <code>ADMIN_KEY</code> environment variable on the backend.
        </p>
      </div>
    </main>
  );
}
