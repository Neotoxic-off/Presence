"use client";

import { useEffect, useState } from "react";
import { Check } from "lucide-react";

import { cn } from "@/lib/utils";
import { toast } from "@/lib/toast";
import {
  addPushDevice,
  base64UrlToBytes,
  currentSubscription,
  getPushKey,
  isPushPreset,
  keyMatches,
  listPushDevices,
  PRESET_LABELS,
  PUSH_PRESETS,
  PUSH_STEPS,
  pushStep,
  pushSupport,
  removePushDevice,
  serviceLabel,
  setPushPreset,
  STEP_LABELS,
  testPushDevice,
  upsertDevice,
  type PushDevice,
  type PushEnvironment,
  type PushPreset,
  type PushStep,
  type PushSupport,
} from "@/lib/push";
import { Button } from "@/components/ui/button";
import { RelativeTime } from "@/components/ui/relative-time";
import { RemoveButton } from "@/components/ui/remove-button";
import { Select } from "@/components/ui/select";
import { ErrorBanner } from "@/components/error-banner";

const SUPPORT_MESSAGES: Partial<Record<PushSupport, string>> = {
  insecure: "Phone notifications need HTTPS: see README → Phone.",
  unsupported: "This browser cannot receive push notifications.",
  blocked:
    "Notifications are blocked for this site: allow them in the browser settings, then open this again.",
};

function messageOf(err: unknown): string {
  return err instanceof Error ? err.message : "Request failed";
}

function browserEnvironment(): PushEnvironment {
  return {
    isSecureContext: window.isSecureContext,
    hasServiceWorker: "serviceWorker" in navigator,
    hasPushManager: "PushManager" in window,
    permission: "Notification" in window ? Notification.permission : "unsupported",
    userAgent: navigator.userAgent,
    maxTouchPoints: navigator.maxTouchPoints,
    standalone: window.matchMedia("(display-mode: standalone)").matches,
  };
}

async function subscribe(): Promise<PushSubscription> {
  await navigator.serviceWorker.register("/sw.js", { scope: "/", updateViaCache: "none" });
  const registration = await navigator.serviceWorker.ready;
  const publicKey = await getPushKey();
  const existing = await registration.pushManager.getSubscription();
  if (existing && keyMatches(existing.options.applicationServerKey, publicKey)) return existing;
  // Made for keys the server no longer has: every push to it would be refused.
  await existing?.unsubscribe();
  return registration.pushManager.subscribe({
    userVisibleOnly: true,
    applicationServerKey: base64UrlToBytes(publicKey),
  });
}

function StepList({ current }: { current: PushStep }): React.JSX.Element {
  const currentIndex = PUSH_STEPS.indexOf(current);
  return (
    <ol className="flex flex-wrap gap-x-4 gap-y-1 text-[13px]">
      {PUSH_STEPS.map((step, index) => (
        <li
          key={step}
          aria-current={step === current ? "step" : undefined}
          className={cn(
            "flex items-center gap-1",
            step === current ? "font-semibold text-foreground" : "text-muted-foreground",
          )}
        >
          {index < currentIndex || current === "done" ? (
            <Check aria-hidden className="size-3.5" />
          ) : (
            <span aria-hidden>{index + 1}.</span>
          )}
          {STEP_LABELS[step]}
        </li>
      ))}
    </ol>
  );
}

interface DeviceRowProps {
  device: PushDevice;
  isCurrent: boolean;
  busy: boolean;
  onPreset: (preset: PushPreset) => void;
  onRemove: () => void;
}

function DeviceRow({
  device,
  isCurrent,
  busy,
  onPreset,
  onRemove,
}: DeviceRowProps): React.JSX.Element {
  const label = serviceLabel(device.service);
  return (
    <li className="flex flex-wrap items-center gap-2 py-2.5">
      <div className="min-w-0 flex-1">
        <p className="truncate text-[13px] font-semibold">
          {label}
          {isCurrent && <span className="font-normal text-muted-foreground"> · this device</span>}
        </p>
        <p className="text-xs text-muted-foreground">
          Added <RelativeTime iso={device.createdAt} now={new Date()} />
        </p>
      </div>
      <Select
        aria-label={`What ${label} gets`}
        className="h-8 text-[13px]"
        value={device.preset}
        disabled={busy}
        onChange={(event) => {
          if (isPushPreset(event.target.value)) onPreset(event.target.value);
        }}
      >
        {PUSH_PRESETS.map((preset) => (
          <option key={preset} value={preset}>
            {PRESET_LABELS[preset]}
          </option>
        ))}
      </Select>
      <RemoveButton
        label={`Remove ${label}`}
        question={`Remove ${label}?`}
        consequence="It stops getting phone notifications."
        action="Remove"
        disabled={busy}
        onConfirm={onRemove}
      />
    </li>
  );
}

/**
 * The user menu's phone notifications: install (iOS), turn on, test, done,
 * then every device of the user with its preset. Push comes on top of Discord.
 */
export function PhoneNotifications(): React.JSX.Element {
  const [support, setSupport] = useState<PushSupport>(() => pushSupport(browserEnvironment()));
  const [devices, setDevices] = useState<PushDevice[] | null>(null);
  const [currentId, setCurrentId] = useState<string | null>(null);
  const [tested, setTested] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    let cancelled = false;
    async function load(): Promise<void> {
      const list = await listPushDevices();
      // A browser that is still subscribed sends it again: it refreshes the keys and tells which row is this device.
      const subscription = support === "ready" ? await currentSubscription() : null;
      // One made for old keys counts as off: "Turn on" subscribes again with the current key.
      const usable =
        subscription !== null &&
        keyMatches(subscription.options.applicationServerKey, await getPushKey());
      const current = usable ? await addPushDevice(subscription.toJSON()) : null;
      if (cancelled) return;
      setDevices(current ? upsertDevice(list, current) : list);
      setCurrentId(current?.id ?? null);
    }
    load().catch((err: unknown) => {
      if (!cancelled) setError(messageOf(err));
    });
    return (): void => {
      cancelled = true;
    };
  }, [support]);

  async function run(action: () => Promise<void>): Promise<void> {
    setBusy(true);
    setError(null);
    try {
      await action();
    } catch (err) {
      setError(messageOf(err));
    } finally {
      setBusy(false);
    }
  }

  async function enable(): Promise<void> {
    // First, while the tap still counts as a user gesture: Safari asks only then.
    const permission = await Notification.requestPermission();
    if (permission !== "granted") {
      if (permission === "denied") setSupport("blocked");
      else setError("Notifications were not allowed on this device.");
      return;
    }
    const device = await addPushDevice((await subscribe()).toJSON());
    setDevices((list) => upsertDevice(list ?? [], device));
    setCurrentId(device.id);
  }

  async function sendTest(id: string): Promise<void> {
    await testPushDevice(id);
    setTested(true);
    toast("Test sent: it should show on this device in a few seconds.");
  }

  async function remove(id: string): Promise<void> {
    await removePushDevice(id);
    if (id === currentId) {
      await (await currentSubscription())?.unsubscribe();
      setCurrentId(null);
      setTested(false);
    }
    setDevices((list) => list?.filter((device) => device.id !== id) ?? null);
  }

  async function changePreset(id: string, preset: PushPreset): Promise<void> {
    const device = await setPushPreset(id, preset);
    setDevices((list) => upsertDevice(list ?? [], device));
  }

  const step = pushStep(support, currentId !== null, tested);
  const supportMessage = SUPPORT_MESSAGES[support];

  return (
    <div className="space-y-4 p-5 text-[13px]">
      {step && <StepList current={step} />}
      {supportMessage && <p className="text-muted-foreground">{supportMessage}</p>}
      {step === "install" && (
        <p className="text-muted-foreground">
          On iPhone and iPad (iOS 16.4 or later), notifications work only from the home screen: tap
          Share, then Add to Home Screen, open Presence from there and come back here.
        </p>
      )}
      {step === "enable" && (
        <div className="space-y-3">
          <p className="text-muted-foreground">
            Get problems and reached goals on this device, on top of Discord and the other
            integrations.
          </p>
          <Button variant="primary" disabled={busy} onClick={() => void run(enable)}>
            Turn on
          </Button>
        </div>
      )}
      {step === "test" && currentId !== null && (
        <div className="space-y-3">
          <p className="text-muted-foreground">Send a test to check that this device gets them.</p>
          <Button
            variant="primary"
            disabled={busy}
            onClick={() => void run(() => sendTest(currentId))}
          >
            Send a test
          </Button>
        </div>
      )}
      {step === "done" && (
        <p className="text-muted-foreground">This device gets phone notifications.</p>
      )}
      <ErrorBanner message={error} />
      {devices !== null && devices.length > 0 && (
        <section aria-label="Your devices">
          <h3 className="text-xs font-semibold text-muted-foreground uppercase">Your devices</h3>
          <ul className="divide-y divide-divider">
            {devices.map((device) => (
              <DeviceRow
                key={device.id}
                device={device}
                isCurrent={device.id === currentId}
                busy={busy}
                onPreset={(preset) => void run(() => changePreset(device.id, preset))}
                onRemove={() => void run(() => remove(device.id))}
              />
            ))}
          </ul>
        </section>
      )}
    </div>
  );
}
