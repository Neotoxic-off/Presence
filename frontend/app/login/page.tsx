"use client";

import { useRouter } from "next/navigation";
import { useState } from "react";

import { Button } from "@/components/ui/button";
import { Card, CardContent } from "@/components/ui/card";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { LogoMark } from "@/components/site-header";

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
                <Label htmlFor="admin-key">Admin key</Label>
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
          The admin key is set with the{" "}
          <code className="font-mono text-xs text-foreground">ADMIN_KEY</code> environment variable
          on the backend.
        </p>
      </div>
    </main>
  );
}
