"use client";

import { useEffect, useRef, useState } from "react";

import {
  createAccount,
  searchApps,
  updateAccount,
  type Account,
  type AppSearchResult,
  type BehaviorProfile,
} from "@/lib/api";
import { GameCapsule } from "@/components/game-capsule";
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

const DBD_APP_ID = 381210;
const SEARCH_DEBOUNCE_MS = 300;

const LABEL_CLASS = "text-[11px] font-medium uppercase tracking-[0.18em]";

const SELECT_CLASS =
  "flex h-9 w-full rounded-md border border-input bg-background px-3 py-1 text-sm shadow-sm transition-colors focus-visible:outline-none focus-visible:ring-1 focus-visible:ring-ring disabled:cursor-not-allowed disabled:opacity-50";

const PROFILES: { value: BehaviorProfile; label: string; hint: string }[] = [
  { value: "Custom", label: "Custom", hint: "downtime driven by the hours below" },
  { value: "Human", label: "Human", hint: "sleeps 8 h, works weekdays — plays ~4-7 h/day" },
  { value: "Nerd", label: "Nerd", hint: "sleeps late & short, meal breaks only — 8 h+ /day" },
  { value: "Shared", label: "Shared account", hint: "several people, near 24/7 with short gaps" },
];

function parseExtraAppIds(raw: string): number[] {
  return raw
    .split(/[,\s]+/)
    .map((part) => Number(part.trim()))
    .filter((id) => Number.isInteger(id) && id > 0);
}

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
}

export function AccountForm({ editing, onSaved, onCancelEdit }: AccountFormProps) {
  const [username, setUsername] = useState("");
  const [password, setPassword] = useState("");
  const [guardCode, setGuardCode] = useState("");
  const [gameQuery, setGameQuery] = useState("");
  const [selectedGame, setSelectedGame] = useState<AppSearchResult | null>(null);
  const [results, setResults] = useState<AppSearchResult[]>([]);
  const [dropdownOpen, setDropdownOpen] = useState(false);
  const [humanizeHours, setHumanizeHours] = useState("0");
  const [profile, setProfile] = useState<BehaviorProfile>("Custom");
  const [extraAppIds, setExtraAppIds] = useState("");
  const [richPresence, setRichPresence] = useState("");
  const [sharedSecret, setSharedSecret] = useState("");
  const [error, setError] = useState<string | null>(null);
  const [saving, setSaving] = useState(false);
  const gameFieldRef = useRef<HTMLDivElement>(null);

  useEffect(() => {
    if (editing) {
      setUsername(editing.username);
      setPassword("");
      setGuardCode("");
      setGameQuery(editing.gameName ?? String(editing.appId));
      setHumanizeHours(String(editing.humanizeHours));
      setProfile(editing.profile ?? "Custom");
      setExtraAppIds(editing.extraAppIds.join(", "));
      setRichPresence(
        Object.entries(editing.richPresence ?? {})
          .map(([key, value]) => `${key}=${value}`)
          .join("\n"),
      );
      setSharedSecret("");
    } else {
      setUsername("");
      setPassword("");
      setGuardCode("");
      setGameQuery("");
      setHumanizeHours("0");
      setProfile("Custom");
      setExtraAppIds("");
      setRichPresence("");
      setSharedSecret("");
    }
    setSelectedGame(null);
    setResults([]);
    setDropdownOpen(false);
    setError(null);
  }, [editing]);

  // Search by name; a raw numeric query is treated as a direct app id, and
  // the stored game name shown when editing should not trigger a search.
  useEffect(() => {
    const query = gameQuery.trim();
    if (
      selectedGame ||
      query.length < 2 ||
      /^\d+$/.test(query) ||
      query === (editing?.gameName ?? "")
    ) {
      setResults([]);
      setDropdownOpen(false);
      return;
    }

    const timer = setTimeout(async () => {
      try {
        const found = await searchApps(query);
        setResults(found);
        setDropdownOpen(found.length > 0);
      } catch {
        setResults([]);
        setDropdownOpen(false);
      }
    }, SEARCH_DEBOUNCE_MS);

    return () => clearTimeout(timer);
  }, [gameQuery, selectedGame, editing]);

  useEffect(() => {
    function handleClickOutside(event: MouseEvent) {
      if (!gameFieldRef.current?.contains(event.target as Node)) {
        setDropdownOpen(false);
      }
    }
    document.addEventListener("mousedown", handleClickOutside);
    return () => document.removeEventListener("mousedown", handleClickOutside);
  }, []);

  function resolveAppId(): number | undefined {
    if (selectedGame) {
      return selectedGame.appId;
    }
    const query = gameQuery.trim();
    if (/^\d+$/.test(query)) {
      return Number(query);
    }
    return undefined;
  }

  async function handleSubmit(event: React.FormEvent<HTMLFormElement>) {
    event.preventDefault();

    const appId = resolveAppId();
    if (!editing && appId === undefined && gameQuery.trim() !== "") {
      setError("Pick a game from the suggestions or enter a numeric app id.");
      return;
    }

    setSaving(true);
    setError(null);

    const input = {
      username: username.trim(),
      password: password || undefined,
      guardCode: guardCode || undefined,
      appId: appId ?? (editing ? editing.appId : DBD_APP_ID),
      extraAppIds: parseExtraAppIds(extraAppIds),
      gameName:
        selectedGame?.name ??
        (!editing && appId === undefined ? "Dead by Daylight" : undefined),
      humanizeHours: Math.min(Math.max(Number(humanizeHours) || 0, 0), 20),
      profile,
      richPresence: parseRichPresence(richPresence),
      sharedSecret: sharedSecret || undefined,
    };

    try {
      if (editing) {
        await updateAccount(editing.username, input);
      } else {
        await createAccount(input);
      }
      onSaved();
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
            : "The password is only used for the first login; a refresh token is stored afterwards."}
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
            <div className="relative space-y-2" ref={gameFieldRef}>
              <Label htmlFor="game" className={LABEL_CLASS}>
                Game
              </Label>
              <Input
                id="game"
                value={gameQuery}
                onChange={(event) => {
                  setGameQuery(event.target.value);
                  setSelectedGame(null);
                }}
                onFocus={() => setDropdownOpen(results.length > 0)}
                placeholder="search by name, or app id"
                autoComplete="off"
              />
              {dropdownOpen && (
                <ul className="absolute left-0 top-full z-20 mt-1 max-h-64 w-full min-w-[20rem] max-w-[90vw] overflow-y-auto rounded-md border border-border bg-popover py-1 shadow-lg">
                  {results.map((result) => (
                    <li key={result.appId}>
                      <button
                        type="button"
                        className="flex w-full items-center gap-3 px-3 py-2 text-left text-sm transition-colors hover:bg-accent"
                        onClick={() => {
                          setSelectedGame(result);
                          setGameQuery(result.name);
                          setDropdownOpen(false);
                        }}
                      >
                        <GameCapsule appId={result.appId} className="h-8 w-[84px]" />
                        <span className="min-w-0 flex-1 truncate">{result.name}</span>
                        <span className="shrink-0 text-xs text-muted-foreground">
                          {result.appId}
                        </span>
                      </button>
                    </li>
                  ))}
                </ul>
              )}
              {(selectedGame || editing) && (
                <p className="text-xs text-muted-foreground">
                  {selectedGame
                    ? `App ID ${selectedGame.appId}`
                    : `Current: ${editing!.appId}`}
                </p>
              )}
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
            <div className="space-y-2 sm:col-span-2">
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
            <div className="space-y-2">
              <Label htmlFor="extraAppIds" className={LABEL_CLASS}>
                Extra games
              </Label>
              <Input
                id="extraAppIds"
                value={extraAppIds}
                onChange={(event) => setExtraAppIds(event.target.value)}
                placeholder="app ids, comma-separated"
                autoComplete="off"
              />
              <p className="text-xs text-muted-foreground">
                Farmed alongside the main game; stats track the main one.
              </p>
            </div>
            <div className="space-y-2">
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
          </div>

          <div className="flex flex-wrap items-center justify-between gap-4">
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
            <div className="flex gap-2">
              {editing && (
                <Button type="button" variant="outline" onClick={onCancelEdit}>
                  Cancel
                </Button>
              )}
              <Button type="submit" disabled={saving}>
                {saving ? "Saving…" : editing ? "Save changes" : "Add account"}
              </Button>
            </div>
          </div>

          {error && <p className="text-sm text-destructive">{error}</p>}
        </form>
      </CardContent>
    </Card>
  );
}
