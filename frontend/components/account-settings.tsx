"use client";

import { useState } from "react";

import {
  CUSTOM_GAME_TITLE_MAX_LENGTH,
  isBehaviorProfile,
  isOnlineStatus,
  updateAccount,
  type Account,
  type BehaviorProfile,
  type OnlineStatus,
} from "@/lib/api";
import { profileOptionLabel, type ScheduleDay } from "@/lib/account-tools";
import { toast } from "@/lib/toast";
import { formatRichPresence, parseRichPresence } from "@/lib/rich-presence";
import { ScheduleWeek, useScheduleWeek } from "@/components/schedule-week";
import { Button } from "@/components/ui/button";
import { Dialog } from "@/components/ui/dialog";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { Select } from "@/components/ui/select";
import { Checkbox } from "@/components/ui/checkbox";

const LABEL_CLASS = "text-[13px] font-medium text-muted-foreground";
const HINT_CLASS = "text-[13px] text-muted-foreground";

const PROFILES: { value: BehaviorProfile; label: string; hint: string }[] = [
  { value: "Custom", label: "Custom", hint: "downtime driven by the daily breaks below" },
  {
    value: "Human",
    label: "Human",
    hint: "sleeps 8 h, works weekdays — plays ~5-8 h on weekdays, more on weekends",
  },
  { value: "Nerd", label: "Nerd", hint: "sleeps late & short, meal breaks only — ~15 h/day" },
  { value: "Shared", label: "Shared account", hint: "several people, ~20 h/day with short gaps" },
];

export const ONLINE_STATUS_OPTIONS: { value: OnlineStatus; label: string }[] = [
  { value: "auto", label: "Auto (switches between Online and Away)" },
  { value: "online", label: "Online" },
  { value: "away", label: "Away" },
  { value: "invisible", label: "Invisible" },
  { value: "offline", label: "Offline" },
];

const MAX_HUMANIZE_HOURS = 20;

interface AccountSettingsProps {
  /** Frozen copy: live pushes must not reset the fields being edited. */
  account: Account;
  onClose: () => void;
}

/** Per-account settings; rarely used ones sit under "Advanced". */
export function AccountSettings({ account, onClose }: AccountSettingsProps): React.JSX.Element {
  const [onlineStatus, setOnlineStatus] = useState<OnlineStatus>(account.onlineStatus);
  const [profile, setProfile] = useState<BehaviorProfile>(account.profile);
  const [humanizeHours, setHumanizeHours] = useState(String(account.humanizeHours));
  const [farmCards, setFarmCards] = useState(account.farmCards);
  const [includeMessageText, setIncludeMessageText] = useState(account.includeMessageText);
  const [richPresence, setRichPresence] = useState(formatRichPresence(account.richPresence));
  const [customTitle, setCustomTitle] = useState(account.customGameTitle ?? "");
  const [error, setError] = useState<string | null>(null);
  const [saving, setSaving] = useState(false);
  const week = useScheduleWeek(account.username);
  // The preview knows only the saved daily breaks, so Custom's hours hide while they are edited.
  const weekFor = (option: BehaviorProfile): ScheduleDay[] =>
    option === "Custom" && Number(humanizeHours) !== account.humanizeHours ? [] : week;

  async function handleSubmit(event: React.SubmitEvent<HTMLFormElement>): Promise<void> {
    event.preventDefault();
    setSaving(true);
    setError(null);

    try {
      await updateAccount(account.username, {
        onlineStatus,
        profile,
        humanizeHours: Math.min(Math.max(Number(humanizeHours) || 0, 0), MAX_HUMANIZE_HOURS),
        farmCards,
        includeMessageText,
        richPresence: parseRichPresence(richPresence),
        // Always sent: the field shows the stored title, so blank means "off".
        customGameTitle: customTitle.trim(),
      });
      toast(`Saved the settings of ${account.personaName ?? account.username}.`);
      onClose();
    } catch (err) {
      setError(err instanceof Error ? err.message : "Request failed");
    } finally {
      setSaving(false);
    }
  }

  return (
    <Dialog title={`Settings · ${account.personaName ?? account.username}`} onClose={onClose}>
      <form
        onSubmit={(event) => {
          void handleSubmit(event);
        }}
        className="space-y-4 p-4"
      >
        <div className="space-y-2">
          <Label htmlFor="onlineStatus" className={LABEL_CLASS}>
            Online status
          </Label>
          <Select
            id="onlineStatus"
            value={onlineStatus}
            onChange={(event) => {
              const next = event.target.value;
              if (isOnlineStatus(next)) setOnlineStatus(next);
            }}
            className="w-full"
          >
            {ONLINE_STATUS_OPTIONS.map((option) => (
              <option key={option.value} value={option.value}>
                {option.label}
              </option>
            ))}
          </Select>
          <p className={HINT_CLASS}>
            Invisible and Offline: friends don&apos;t see you, playtime still counts.
          </p>
        </div>

        <div className="space-y-2">
          <Label htmlFor="profile" className={LABEL_CLASS}>
            Behaviour profile
          </Label>
          <Select
            id="profile"
            value={profile}
            onChange={(event) => {
              const next = event.target.value;
              if (isBehaviorProfile(next)) setProfile(next);
            }}
            className="w-full"
          >
            {PROFILES.map((option) => (
              <option key={option.value} value={option.value}>
                {profileOptionLabel(option.label, weekFor(option.value), option.value)}
              </option>
            ))}
          </Select>
          <p className={HINT_CLASS}>{PROFILES.find((option) => option.value === profile)?.hint}</p>
          <ScheduleWeek days={weekFor(profile)} profile={profile} />
        </div>

        {profile === "Custom" && (
          <div className="space-y-2">
            <Label htmlFor="humanizeHours" className={LABEL_CLASS}>
              Daily breaks (hours)
            </Label>
            <Input
              id="humanizeHours"
              type="number"
              min={0}
              max={MAX_HUMANIZE_HOURS}
              step={0.5}
              value={humanizeHours}
              onChange={(event) => {
                setHumanizeHours(event.target.value);
              }}
              className="w-28"
            />
          </div>
        )}

        <label className="flex items-center gap-2 text-sm">
          <Checkbox
            checked={farmCards}
            onChange={(event) => {
              setFarmCards(event.target.checked);
            }}
          />
          Farm trading card drops
        </label>

        <div className="space-y-1">
          <label className="flex items-center gap-2 text-sm">
            <Checkbox
              checked={includeMessageText}
              aria-describedby="includeMessageTextHint"
              onChange={(event) => {
                setIncludeMessageText(event.target.checked);
              }}
            />
            Quote private messages in pings
          </label>
          <p id="includeMessageTextHint" className={HINT_CLASS}>
            Off: a new message only says who wrote. On: its first 200 characters are quoted in the
            webhook post. Messages are never marked read.
          </p>
        </div>

        <details className="rounded-md border border-border">
          <summary className="cursor-pointer px-3 py-2 text-[13px] font-medium text-muted-foreground">
            Advanced
          </summary>
          <div className="space-y-4 border-t border-divider p-3">
            <div className="space-y-2">
              <Label htmlFor="customTitle" className={LABEL_CLASS}>
                Custom in-game title
              </Label>
              <Input
                id="customTitle"
                value={customTitle}
                onChange={(event) => {
                  setCustomTitle(event.target.value);
                }}
                placeholder="optional — e.g. Idling for cards"
                maxLength={CUSTOM_GAME_TITLE_MAX_LENGTH}
                autoComplete="off"
              />
              <p className={HINT_CLASS}>
                Shown on the profile as the game being played; the real games still collect
                playtime. Empty = off.
              </p>
            </div>

            <div className="space-y-2">
              <Label htmlFor="richPresence" className={LABEL_CLASS}>
                Rich presence
              </Label>
              <textarea
                id="richPresence"
                value={richPresence}
                onChange={(event) => {
                  setRichPresence(event.target.value);
                }}
                placeholder={"steam_display=#Status_InLobby\nstatus=In Lobby"}
                rows={2}
                className="flex w-full rounded-md border border-input bg-background px-3 py-1 text-sm transition-colors placeholder:text-muted-foreground hover:border-meter"
              />
              <p className={HINT_CLASS}>Optional game-specific key=value tokens, one per line.</p>
            </div>
          </div>
        </details>

        {error && (
          <p role="alert" className="text-[13px] text-destructive">
            {error}
          </p>
        )}

        <div className="flex justify-end gap-2">
          <Button type="button" variant="outline" onClick={onClose}>
            Cancel
          </Button>
          <Button type="submit" variant="primary" pending={saving}>
            Save
          </Button>
        </div>
      </form>
    </Dialog>
  );
}
