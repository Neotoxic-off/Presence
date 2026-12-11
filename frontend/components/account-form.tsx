"use client";

import { useEffect, useState } from "react";

import {
  CUSTOM_GAME_TITLE_MAX_LENGTH,
  createAccount,
  updateAccount,
  type Account,
  type BehaviorProfile,
} from "@/lib/api";
import { Button } from "@/components/ui/button";
import {
  Card,
  CardContent,
  CardDescription,
  CardHeader,
  CardTitle,
} from "@/components/ui/card";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";

const LABEL_CLASS = "text-[11px] font-medium uppercase tracking-[0.18em]";

const SELECT_CLASS =
  "flex h-9 w-full rounded-md border border-input bg-background px-3 py-1 text-sm shadow-sm transition-colors focus-visible:outline-none focus-visible:ring-1 focus-visible:ring-ring disabled:cursor-not-allowed disabled:opacity-50";

const PROFILES: { value: BehaviorProfile; label: string; hint: string }[] = [
  { value: "Custom", label: "Custom", hint: "downtime driven by the hours below" },
  { value: "Human", label: "Human", hint: "sleeps 8 h, works weekdays — plays ~4-7 h/day" },
  { value: "Nerd", label: "Nerd", hint: "sleeps late & short, meal breaks only — 8 h+ /day" },
  { value: "Shared", label: "Shared account", hint: "several people, near 24/7 with short gaps" },
];

function parseRichPresence(raw: string): Record<string, string> {
  const pairs: Record<string, string> = {};
  for (const line of raw.split("\n")) {
    const index = line.indexOf("=");
    if (index <= 0) continue;
    const key = line.slice(0, index).trim();
    const value = line.slice(index + 1).trim();
    if (key && value) pairs[key] = value;
  }
  return pairs;
}

interface AccountFormProps {
  editing: Account | null;
  onSaved: () => void;
  onCancelEdit: () => void;
  /** Called after a brand-new account is created, so the game picker can open. */
  onCreated?: (username: string) => void;
}

/**
 * Step 1 of onboarding: the account itself (credentials only). Games are
 * picked afterwards from the catalog. Editing additionally exposes the
 * behavior profile and rich presence.
 */
export function AccountForm({ editing, onSaved, onCancelEdit, onCreated }: AccountFormProps) {
  const [username, setUsername] = useState("");
  const [password, setPassword] = useState("");
  const [guardCode, setGuardCode] = useState("");
  const [sharedSecret, setSharedSecret] = useState("");
  const [humanizeHours, setHumanizeHours] = useState("0");
  const [profile, setProfile] = useState<BehaviorProfile>("Custom");
  const [richPresence, setRichPresence] = useState("");
  const [webhook, setWebhook] = useState("");
  const [customTitle, setCustomTitle] = useState("");
  const [error, setError] = useState<string | null>(null);
  const [saving, setSaving] = useState(false);

  useEffect(() => {
    if (editing) {
      setUsername(editing.username);
      setHumanizeHours(String(editing.humanizeHours));
      setProfile(editing.profile ?? "Custom");
      setRichPresence(
        Object.entries(editing.richPresence ?? {})
          .map(([key, value]) => `${key}=${value}`)
          .join("\n"),
      );
      setCustomTitle(editing.customGameTitle ?? "");
    } else {
      setUsername("");
      setHumanizeHours("0");
      setProfile("Custom");
      setRichPresence("");
      setCustomTitle("");
    }
    setPassword("");
    setGuardCode("");
    setSharedSecret("");
    setWebhook("");
    setError(null);
  }, [editing]);

  async function handleSubmit(event: React.FormEvent<HTMLFormElement>) {
    event.preventDefault();
    setSaving(true);
    setError(null);

    try {
      if (editing) {
        await updateAccount(editing.username, {
          password: password || undefined,
          guardCode: guardCode || undefined,
          sharedSecret: sharedSecret || undefined,
          humanizeHours: Math.min(Math.max(Number(humanizeHours) || 0, 0), 20),
          profile,
          richPresence: parseRichPresence(richPresence),
          // Only sent when touched: an empty field would clear the stored one.
          discordWebhookUrl: webhook.trim() ? webhook.trim() : undefined,
          // Always sent: the field shows the stored title, so blank means "off".
          customGameTitle: customTitle.trim(),
        });
        onSaved();
      } else {
        const name = username.trim();
        await createAccount({
          username: name,
          password: password || undefined,
          guardCode: guardCode || undefined,
          sharedSecret: sharedSecret || undefined,
        });
        onCreated?.(name);
      }
    } catch (err) {
      setError(err instanceof Error ? err.message : "Request failed");
    } finally {
      setSaving(false);
    }
  }

  return (
    <Card className="rise-in">
      <CardHeader>
        <CardTitle className="text-[11px] font-semibold uppercase tracking-[0.25em] text-muted-foreground">
          {editing ? `Edit ${editing.username}` : "Add account"}
        </CardTitle>
        <CardDescription>
          {editing
            ? "Password and Steam Guard code are only needed if no token is stored yet."
            : "Step 1 — credentials only. You pick the games from the catalog right after."}
        </CardDescription>
      </CardHeader>
      <CardContent>
        <form onSubmit={handleSubmit} className="space-y-5">
          <div className="grid grid-cols-1 gap-4 sm:grid-cols-2 lg:grid-cols-4">
            <div className="space-y-2">
              <Label htmlFor="username" className={LABEL_CLASS}>
                Username
              </Label>
              <Input
                id="username"
                value={username}
                onChange={(event) => setUsername(event.target.value)}
                placeholder="steam login"
                required
                disabled={editing !== null}
              />
            </div>
            <div className="space-y-2">
              <Label htmlFor="password" className={LABEL_CLASS}>
                Password
              </Label>
              <Input
                id="password"
                type="password"
                value={password}
                onChange={(event) => setPassword(event.target.value)}
                placeholder={editing?.hasPassword ? "unchanged" : "first login only"}
              />
            </div>
            <div className="space-y-2">
              <Label htmlFor="guardCode" className={LABEL_CLASS}>
                Steam Guard code
              </Label>
              <Input
                id="guardCode"
                value={guardCode}
                onChange={(event) => setGuardCode(event.target.value)}
                placeholder="only if asked"
              />
            </div>
            <div className="space-y-2">
              <Label htmlFor="sharedSecret" className={LABEL_CLASS}>
                Shared secret (auto 2FA)
              </Label>
              <Input
                id="sharedSecret"
                type="password"
                value={sharedSecret}
                onChange={(event) => setSharedSecret(event.target.value)}
                placeholder={
                  editing?.hasSharedSecret
                    ? "unchanged"
                    : "optional — base64 from your maFile"
                }
                autoComplete="off"
              />
            </div>
            {editing && (
              <div className="space-y-2 sm:col-span-2">
                <Label htmlFor="richPresence" className={LABEL_CLASS}>
                  Rich presence
                </Label>
                <textarea
                  id="richPresence"
                  value={richPresence}
                  onChange={(event) => setRichPresence(event.target.value)}
                  placeholder={"steam_display=#Status_InLobby\nstatus=In Lobby"}
                  rows={2}
                  className="flex w-full rounded-md border border-input bg-background px-3 py-1 text-sm shadow-sm transition-colors placeholder:text-muted-foreground focus-visible:outline-none focus-visible:ring-1 focus-visible:ring-ring"
                />
                <p className="text-xs text-muted-foreground">
                  Optional game-specific key=value tokens, one per line.
                </p>
              </div>
            )}
            {editing && (
              <div className="space-y-2 sm:col-span-2">
                <Label htmlFor="webhook" className={LABEL_CLASS}>
                  Discord webhook
                </Label>
                <Input
                  id="webhook"
                  type="url"
                  value={webhook}
                  onChange={(event) => setWebhook(event.target.value)}
                  placeholder={
                    editing.hasDiscordWebhook
                      ? "unchanged — set for this account"
                      : "optional — defaults to the global webhook"
                  }
                  autoComplete="off"
                />
                <p className="text-xs text-muted-foreground">
                  Sends this account&apos;s notifications to its own channel.
                </p>
              </div>
            )}
            {editing && (
              <div className="space-y-2 sm:col-span-2">
                <Label htmlFor="customTitle" className={LABEL_CLASS}>
                  Custom in-game title
                </Label>
                <Input
                  id="customTitle"
                  value={customTitle}
                  onChange={(event) => setCustomTitle(event.target.value)}
                  placeholder="optional — e.g. Idling for cards"
                  maxLength={CUSTOM_GAME_TITLE_MAX_LENGTH}
                  autoComplete="off"
                />
                <p className="text-xs text-muted-foreground">
                  Shown on the profile as the game being played; the real games still collect playtime. Empty = off.
                </p>
              </div>
            )}
          </div>

          <div className="flex flex-wrap items-center justify-between gap-4">
            {editing ? (
              <div className="flex flex-wrap items-center gap-4">
                <label className="flex items-center gap-2 text-sm text-muted-foreground">
                  Profile
                  <select
                    value={profile}
                    onChange={(event) => setProfile(event.target.value as BehaviorProfile)}
                    className={`${SELECT_CLASS} h-8 w-44`}
                  >
                    {PROFILES.map((option) => (
                      <option key={option.value} value={option.value}>
                        {option.label}
                      </option>
                    ))}
                  </select>
                </label>
                {profile === "Custom" ? (
                  <label className="flex items-center gap-2 text-sm text-muted-foreground">
                    Human breaks
                    <Input
                      type="number"
                      min={0}
                      max={20}
                      step={0.5}
                      value={humanizeHours}
                      onChange={(event) => setHumanizeHours(event.target.value)}
                      className="h-8 w-20"
                    />
                    h / day
                  </label>
                ) : (
                  <span className="text-xs text-muted-foreground">
                    {PROFILES.find((option) => option.value === profile)?.hint}
                  </span>
                )}
              </div>
            ) : (
              <span className="text-xs text-muted-foreground">
                Games, profile and rich presence are configured after creation.
              </span>
            )}
            <div className="flex gap-2">
              {editing && (
                <Button type="button" variant="outline" onClick={onCancelEdit}>
                  Cancel
                </Button>
              )}
              <Button type="submit" disabled={saving}>
                {saving ? "Saving…" : editing ? "Save changes" : "Create account"}
              </Button>
            </div>
          </div>

          {error && <p className="text-sm text-destructive">{error}</p>}
        </form>
      </CardContent>
    </Card>
  );
}
