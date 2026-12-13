"use client";

import { useState } from "react";
import { Backpack, Gamepad2, RefreshCw, TriangleAlert, UserPen, Users } from "lucide-react";

import { isOnlineStatus, updateAccount, type Account, type OnlineStatus } from "@/lib/api";
import {
  getProfile,
  personaNameError,
  PRIVACY_PARTS,
  privacyText,
  renamePersona,
  STEAM_AVATAR_URL,
  STEAM_PRIVACY_URL,
  type Profile,
} from "@/lib/account-tools";
import { isLive } from "@/lib/account-summary";
import { formatMoney, formatRelativeTime } from "@/lib/format";
import {
  estimateNote,
  getFamily,
  getInventory,
  insightFailureOf,
  type BorrowedApp,
  type FamilyReport,
  type FamilyRole,
  type InventoryReport,
} from "@/lib/steam-insights";
import { toast } from "@/lib/toast";
import { cn } from "@/lib/utils";
import { ONLINE_STATUS_OPTIONS } from "@/components/account-settings";
import { GameCapsule } from "@/components/game-capsule";
import { TileBadge } from "@/components/game-tile";
import { ExternalSteamLink } from "@/components/security-section";
import { useCan } from "@/components/session-gate";
import { StatStrip } from "@/components/stat-strip";
import { InsightCard, useInsight } from "@/components/steam-insight-card";
import { LevelCard } from "@/components/steam-progress-cards";
import { TitledSection } from "@/components/titled-section";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { Select } from "@/components/ui/select";

function fetchedText(fetchedAt: string): string {
  return `Read ${formatRelativeTime(fetchedAt, new Date())}`;
}

function InventoryValueLine({ inventory }: { inventory: InventoryReport }): React.JSX.Element {
  const value = inventory.estimatedValue;
  const note = value ? estimateNote(value) : "No market price yet";
  return (
    <div>
      <p className="text-[13px] text-muted-foreground">Estimated market value</p>
      <p className="text-2xl font-semibold tabular-nums">
        {value ? formatMoney(value.amountCents, value.currency) : "—"}
      </p>
      {note !== null && <p className="text-[13px] text-muted-foreground">{note}.</p>}
      <p className="text-[13px] text-muted-foreground">{fetchedText(inventory.fetchedAt)}</p>
    </div>
  );
}

function InventoryCard({ username }: { username: string }): React.JSX.Element {
  const load = useInsight(username, getInventory);

  return (
    <InsightCard
      id="steam-inventory-heading"
      title="Inventory"
      icon={<Backpack />}
      load={load}
      actions={
        <Button
          size="icon"
          variant="ghost"
          aria-label="Refresh inventory"
          title="Refresh inventory"
          onClick={load.reload}
        >
          <RefreshCw className={cn(load.pending && "motion-safe:animate-spin")} />
        </Button>
      }
    >
      {(inventory) => (
        <>
          <StatStrip
            className="grid-cols-2 sm:grid-cols-3"
            stats={[
              { label: "Trading cards", value: inventory.cards.toLocaleString("en-US") },
              { label: "Foil cards", value: inventory.foilCards.toLocaleString("en-US") },
              { label: "Booster packs", value: inventory.boosterPacks.toLocaleString("en-US") },
              { label: "Gems", value: inventory.gems.toLocaleString("en-US") },
              { label: "Backgrounds", value: inventory.backgrounds.toLocaleString("en-US") },
              { label: "Emoticons", value: inventory.emoticons.toLocaleString("en-US") },
            ]}
          />
          <InventoryValueLine inventory={inventory} />
        </>
      )}
    </InsightCard>
  );
}

const ROLE_TONES: Record<FamilyRole, "lavender" | "peach" | "mint"> = {
  adult: "lavender",
  child: "peach",
  member: "mint",
};

function gameNameOf(account: Account, appId: number): string {
  if (appId === account.appId && account.gameName) {
    return account.gameName;
  }
  return account.emulatedByGame.find((game) => game.appId === appId)?.name ?? `App ${appId}`;
}

function memberNameOf(family: FamilyReport, steamId: string): string {
  return family.members.find((member) => member.steamId === steamId)?.name ?? steamId;
}

function BorrowedWarning({
  account,
  family,
  onPickGames,
}: {
  account: Account;
  family: FamilyReport;
  onPickGames: () => void;
}): React.JSX.Element {
  return (
    <div className="flex flex-col gap-2.5 rounded-lg border border-peach/40 bg-secondary p-3">
      <p className="flex items-start gap-2 text-[13px] font-semibold">
        <TriangleAlert className="mt-px size-3.5 shrink-0" aria-hidden />
        Idling a borrowed game blocks its owner from playing it.
      </p>
      <ul className="flex flex-col gap-2">
        {family.borrowedIdledApps.map((app: BorrowedApp) => (
          <li key={app.appId} className="flex items-center gap-3">
            <GameCapsule appId={app.appId} className="h-[27px] w-[72px]" />
            <span className="min-w-0 truncate text-[13px]">
              {gameNameOf(account, app.appId)}
              <span className="text-muted-foreground">
                {" "}
                · from {memberNameOf(family, app.ownerSteamId)}
              </span>
            </span>
          </li>
        ))}
      </ul>
      <Button size="sm" variant="outline" className="self-start" onClick={onPickGames}>
        <Gamepad2 /> Pick other games
      </Button>
    </div>
  );
}

function FamilyCard({
  account,
  onPickGames,
}: {
  account: Account;
  onPickGames: () => void;
}): React.JSX.Element {
  const load = useInsight(account.username, getFamily);

  return (
    <InsightCard id="steam-family-heading" title="Family" icon={<Users />} load={load}>
      {(family) => (
        <>
          {family.borrowedIdledApps.length > 0 && (
            <BorrowedWarning account={account} family={family} onPickGames={onPickGames} />
          )}
          {family.inFamily ? (
            <>
              <p className="flex items-baseline justify-between gap-3">
                <span className="truncate text-sm font-semibold">
                  {family.name ?? "Steam Family"}
                </span>
                <span className="shrink-0 text-[13px] text-muted-foreground tabular-nums">
                  {family.sharedAppCount.toLocaleString("en-US")} shared games
                </span>
              </p>
              <ul aria-label="Family members">
                {family.members.map((member) => (
                  <li
                    key={member.steamId}
                    className="flex items-center justify-between gap-3 border-b border-divider py-2 last:border-b-0"
                  >
                    <span className="min-w-0 truncate text-sm">
                      {member.name ?? member.steamId}
                    </span>
                    <TileBadge tone={ROLE_TONES[member.role]}>{member.role}</TileBadge>
                  </li>
                ))}
              </ul>
            </>
          ) : (
            <p className="text-[13px] text-muted-foreground">Not in a Steam Family.</p>
          )}
        </>
      )}
    </InsightCard>
  );
}

function NameForm({
  username,
  profile,
}: {
  username: string;
  profile: Profile;
}): React.JSX.Element {
  const [name, setName] = useState(profile.personaName ?? "");
  const [saving, setSaving] = useState(false);
  const [message, setMessage] = useState<string | null>(null);
  const error = personaNameError(name, profile.personaName);

  async function save(): Promise<void> {
    setSaving(true);
    setMessage(null);
    try {
      await renamePersona(username, name.trim());
      toast("New profile name sent to Steam.");
      setMessage("Sent — the name changes once Steam confirms it.");
    } catch (failure) {
      const result = insightFailureOf(failure);
      setMessage(result.kind === "not-running" ? "Start the account first." : result.message);
    } finally {
      setSaving(false);
    }
  }

  return (
    <form
      className="flex flex-col gap-1.5"
      onSubmit={(event) => {
        event.preventDefault();
        if (error === null) void save();
      }}
    >
      <Label htmlFor="persona-name" className="text-[13px]">
        Profile name
      </Label>
      <div className="flex items-center gap-2">
        <Input
          id="persona-name"
          value={name}
          autoComplete="off"
          spellCheck={false}
          aria-invalid={error !== null && name !== (profile.personaName ?? "")}
          aria-describedby="persona-name-status"
          className="h-8"
          onChange={(event) => {
            setName(event.target.value);
          }}
        />
        <Button size="sm" type="submit" disabled={error !== null} pending={saving}>
          Rename
        </Button>
      </div>
      <p
        id="persona-name-status"
        role="status"
        className="text-[13px] text-muted-foreground empty:hidden"
      >
        {message ?? (name.trim() === (profile.personaName ?? "") ? null : error)}
      </p>
    </form>
  );
}

function OnlineStatusField({ account }: { account: Account }): React.JSX.Element {
  const [saving, setSaving] = useState(false);

  async function change(status: OnlineStatus): Promise<void> {
    setSaving(true);
    try {
      await updateAccount(account.username, { onlineStatus: status });
      toast("Online status saved.");
    } catch (failure) {
      toast(failure instanceof Error ? failure.message : "Request failed");
    } finally {
      setSaving(false);
    }
  }

  return (
    <div className="flex flex-col gap-1.5">
      <Label htmlFor="online-status" className="text-[13px]">
        Online status shown to friends
      </Label>
      <Select
        id="online-status"
        value={account.onlineStatus}
        disabled={saving}
        aria-busy={saving}
        onChange={(event) => {
          const next = event.target.value;
          if (isOnlineStatus(next)) void change(next);
        }}
        className="h-8 w-full"
      >
        {ONLINE_STATUS_OPTIONS.map((option) => (
          <option key={option.value} value={option.value}>
            {option.label}
          </option>
        ))}
      </Select>
      <p className="text-[13px] text-muted-foreground">
        The game stays announced whatever the status.
      </p>
    </div>
  );
}

function ProfileCard({ account }: { account: Account }): React.JSX.Element {
  const load = useInsight(account.username, getProfile);
  const canRename = useCan("editProfile");

  return (
    <InsightCard id="account-profile-heading" title="Steam profile" icon={<UserPen />} load={load}>
      {(profile) => (
        <>
          {canRename ? (
            <NameForm username={account.username} profile={profile} />
          ) : (
            <p className="text-sm">
              <span className="text-muted-foreground">Profile name </span>
              {profile.personaName ?? "Unknown"}
            </p>
          )}
          <OnlineStatusField account={account} />
          <div className="flex flex-col gap-1.5 border-t border-divider pt-3">
            <h3 className="text-[13px] font-semibold">Privacy</h3>
            {profile.privacy ? (
              <dl className="grid grid-cols-[auto_1fr] gap-x-6 gap-y-1 text-[13px]">
                {PRIVACY_PARTS.map((part) => (
                  <div key={part.key} className="contents">
                    <dt className="text-muted-foreground">{part.label}</dt>
                    <dd>{privacyText(profile.privacy?.[part.key] ?? "unknown")}</dd>
                  </div>
                ))}
              </dl>
            ) : (
              <p className="text-[13px] text-muted-foreground">Steam did not answer for privacy.</p>
            )}
            <p className="flex flex-wrap gap-x-4 gap-y-1">
              <ExternalSteamLink href={STEAM_PRIVACY_URL}>
                Change privacy on Steam
              </ExternalSteamLink>
              <ExternalSteamLink href={STEAM_AVATAR_URL}>Change avatar on Steam</ExternalSteamLink>
            </p>
          </div>
        </>
      )}
    </InsightCard>
  );
}

/**
 * What friends see of the account. The cards that read the live session
 * remount when it goes live or drops, so they load fresh data.
 */
export function ProfileSection({
  account,
  onPickGames,
}: {
  account: Account;
  onPickGames: () => void;
}): React.JSX.Element {
  const session = isLive(account.status) ? "live" : "off";

  return (
    <>
      <TitledSection title="Level and badges">
        <LevelCard key={session} username={account.username} />
      </TitledSection>
      <TitledSection title="Inventory">
        <InventoryCard key={session} username={account.username} />
      </TitledSection>
      <TitledSection title="Family">
        <FamilyCard key={session} account={account} onPickGames={onPickGames} />
      </TitledSection>
      <TitledSection title="Steam name and online status">
        <ProfileCard account={account} />
      </TitledSection>
    </>
  );
}
