"use client";

import { useState } from "react";
import { Award, ExternalLink, ListChecks, ShieldCheck, TriangleAlert } from "lucide-react";

import { formatRelativeTime } from "@/lib/format";
import { insightFailureOf } from "@/lib/steam-insights";
import {
  cardSetLabel,
  clearDiscoveryQueue,
  getDiscoveryState,
  getPrivacy,
  getProgress,
  levelPercent,
  privacyLabel,
  setDiscoveryEnabled,
  type CardSetProgress,
  type DiscoveryState,
  type PrivacyReport,
  type PrivacyState,
  type ProgressReport,
} from "@/lib/steam-progress";
import { toast } from "@/lib/toast";
import { GameCapsule } from "@/components/game-capsule";
import { TileBadge } from "@/components/game-tile";
import { InsightCard, useInsight } from "@/components/steam-insight-card";
import { useCan } from "@/components/session-gate";
import { Button } from "@/components/ui/button";

function LevelMeter({ report }: { report: ProgressReport }): React.JSX.Element {
  const percent = levelPercent(report);
  return (
    <div className="flex items-center gap-4">
      <span
        aria-hidden
        className="grid size-14 shrink-0 place-items-center rounded-full border-2 border-lavender text-xl font-semibold tabular-nums"
      >
        {report.level}
      </span>
      <div className="flex min-w-0 flex-1 flex-col gap-1.5">
        <p className="text-sm font-semibold">Steam level {report.level}</p>
        {percent !== null && (
          <div
            role="meter"
            aria-label={`Progress to level ${report.level + 1}`}
            aria-valuemin={0}
            aria-valuemax={100}
            aria-valuenow={Math.round(percent)}
            className="h-1 rounded-sm bg-secondary"
          >
            <div
              className="h-1 animate-fill rounded-sm bg-meter"
              style={{ width: `${Math.max(2, percent)}%` }}
            />
          </div>
        )}
        <p className="text-[13px] text-muted-foreground tabular-nums">
          {report.xpToNextLevel === null
            ? `Level ${report.level + 1} at ${report.nextLevelXp.toLocaleString("en-US")} XP`
            : `${report.xpToNextLevel.toLocaleString("en-US")} XP to level ${report.level + 1}`}
        </p>
      </div>
    </div>
  );
}

function CardSetRow({ set }: { set: CardSetProgress }): React.JSX.Element {
  return (
    <li className="flex items-center gap-3 border-b border-divider py-2 last:border-b-0">
      <GameCapsule appId={set.appId} className="h-[27px] w-[72px]" />
      <span className="flex min-w-0 flex-1 flex-col">
        <span className="truncate text-[13px] font-medium">{set.name}</span>
        <span className="text-xs text-muted-foreground tabular-nums">{cardSetLabel(set)}</span>
      </span>
      {set.badgeLevel > 0 && (
        <span className="shrink-0 text-xs text-muted-foreground tabular-nums">
          Badge level {set.badgeLevel}
        </span>
      )}
    </li>
  );
}

function CardSets({ report }: { report: ProgressReport }): React.JSX.Element {
  const sets = report.cardSets;
  if (sets === null) {
    return (
      <p className="text-[13px] text-muted-foreground">
        The badges page could not be read, so card sets are unknown for now.
      </p>
    );
  }
  if (sets.closest.length === 0) {
    return <p className="text-[13px] text-muted-foreground">No trading cards collected yet.</p>;
  }
  return (
    <div className="flex flex-col gap-1">
      <p className="text-[13px] text-muted-foreground tabular-nums">
        {sets.complete} complete · {sets.partial} partial card sets
      </p>
      <ul aria-label="Closest card sets">
        {sets.closest.map((set) => (
          <CardSetRow key={set.appId} set={set} />
        ))}
      </ul>
    </div>
  );
}

export function LevelCard({ username }: { username: string }): React.JSX.Element {
  const load = useInsight(username, getProgress);

  return (
    <InsightCard id="steam-level-heading" title="Level and badges" icon={<Award />} load={load}>
      {(report) => (
        <>
          <LevelMeter report={report} />
          {report.communityBadge && (
            <p className="text-[13px] text-muted-foreground tabular-nums">
              Community badge: {report.communityBadge.completed} / {report.communityBadge.total}{" "}
              tasks done
            </p>
          )}
          <CardSets report={report} />
        </>
      )}
    </InsightCard>
  );
}

const STATE_TONES: Record<Exclude<PrivacyState, "unknown">, "mint" | "lavender" | "peach"> = {
  public: "mint",
  friendsOnly: "lavender",
  private: "peach",
};

function PrivacyValue({ state }: { state: PrivacyState }): React.JSX.Element {
  if (state === "unknown") {
    return <span className="text-[13px] text-muted-foreground">{privacyLabel(state)}</span>;
  }
  return <TileBadge tone={STATE_TONES[state]}>{privacyLabel(state)}</TileBadge>;
}

function PrivacyRows({ privacy }: { privacy: PrivacyReport }): React.JSX.Element {
  const rows: [string, PrivacyState][] = [
    ["Profile", privacy.profile],
    ["Game details", privacy.gameDetails],
    ["Inventory", privacy.inventory],
    ["Friends list", privacy.friends],
  ];
  return (
    <dl>
      {rows.map(([label, state]) => (
        <div
          key={label}
          className="flex items-center justify-between gap-3 border-b border-divider py-2 last:border-b-0"
        >
          <dt className="text-sm">{label}</dt>
          <dd>
            <PrivacyValue state={state} />
          </dd>
        </div>
      ))}
    </dl>
  );
}

export function PrivacyCard({ username }: { username: string }): React.JSX.Element {
  const load = useInsight(username, getPrivacy);

  return (
    <InsightCard id="steam-privacy-heading" title="Privacy" icon={<ShieldCheck />} load={load}>
      {(privacy) => (
        <>
          {privacy.warnings.length > 0 && (
            <div className="flex flex-col gap-2 rounded-lg border border-peach/40 bg-secondary p-3">
              {privacy.warnings.map((warning) => (
                <p key={warning.setting} className="flex items-start gap-2 text-[13px]">
                  <TriangleAlert className="mt-px size-3.5 shrink-0" aria-hidden />
                  <span>
                    <span className="font-semibold">No {warning.feature.toLowerCase()}.</span>{" "}
                    {warning.message}
                  </span>
                </p>
              ))}
            </div>
          )}
          <PrivacyRows privacy={privacy} />
          <a
            href={privacy.settingsUrl}
            target="_blank"
            rel="noreferrer"
            className="inline-flex items-center gap-1.5 self-start text-[13px] text-muted-foreground underline-offset-4 hover:text-foreground hover:underline"
          >
            Open Steam privacy settings <ExternalLink className="size-3.5" aria-hidden />
          </a>
        </>
      )}
    </InsightCard>
  );
}

function DiscoveryBody({
  username,
  state,
  onChange,
}: {
  username: string;
  state: DiscoveryState;
  onChange: () => void;
}): React.JSX.Element {
  const [saving, setSaving] = useState(false);
  const [clearing, setClearing] = useState(false);
  const [message, setMessage] = useState<string | null>(null);
  const canClear = useCan("clearDiscoveryQueue");

  async function toggle(enabled: boolean): Promise<void> {
    setSaving(true);
    try {
      await setDiscoveryEnabled(username, enabled);
      onChange();
    } catch (error) {
      const failure = insightFailureOf(error);
      setMessage(failure.kind === "failed" ? failure.message : "Start the account first.");
    } finally {
      setSaving(false);
    }
  }

  async function clear(): Promise<void> {
    setClearing(true);
    setMessage(null);
    try {
      toast((await clearDiscoveryQueue(username)).message);
      onChange();
    } catch (error) {
      const failure = insightFailureOf(error);
      setMessage(
        failure.kind === "not-running" ? "Start the account to clear its queue." : failure.message,
      );
    } finally {
      setClearing(false);
    }
  }

  return (
    <>
      <label className="flex items-center gap-2 text-[13px]">
        <input
          type="checkbox"
          className="size-4 accent-foreground"
          checked={state.enabled}
          disabled={saving}
          onChange={(event) => void toggle(event.target.checked)}
        />
        Clear it once a day while the account runs
      </label>
      {canClear && (
        <Button size="sm" className="self-start" pending={clearing} onClick={() => void clear()}>
          {!clearing && <ListChecks />}{" "}
          {clearing ? "Clearing… about a minute" : "Clear discovery queue"}
        </Button>
      )}
      <p role="status" className="text-[13px] empty:hidden">
        {message}
      </p>
      {state.lastRun && (
        <p className="text-[13px] text-muted-foreground tabular-nums">
          {state.lastRun.message} · {formatRelativeTime(state.lastRun.at, new Date())}
        </p>
      )}
      <p className="text-[13px] text-muted-foreground">
        Sale events have rewarded a trading card per cleared queue, up to three a day. Rewards
        depend on Valve&apos;s current sale rules: outside a sale, clearing usually earns nothing.
      </p>
    </>
  );
}

export function DiscoveryCard({ username }: { username: string }): React.JSX.Element {
  const load = useInsight(username, getDiscoveryState);

  return (
    <InsightCard
      id="steam-discovery-heading"
      title="Discovery queue"
      icon={<ListChecks />}
      load={load}
    >
      {(state) => <DiscoveryBody username={username} state={state} onChange={load.reload} />}
    </InsightCard>
  );
}
