import { ensureOk, readJson } from "@/lib/api";
import { arrayOf, isString, objectOf, oneOf, type Guard } from "@/lib/json-guards";

/** Mirrors PushPreset in backend/Notifications/PushSubscriptionStore.cs. */
export const PUSH_PRESETS = ["important", "everything", "off"] as const;
export type PushPreset = (typeof PUSH_PRESETS)[number];

export const PRESET_LABELS: Record<PushPreset, string> = {
  important: "Problems and goals",
  everything: "Everything",
  off: "Off",
};

/** A device as the backend lists it: never its endpoint or keys. */
export interface PushDevice {
  id: string;
  service: string;
  createdAt: string;
  preset: PushPreset;
}

export const isPushPreset: Guard<PushPreset> = oneOf(PUSH_PRESETS);

const isPushDevice: Guard<PushDevice> = objectOf<PushDevice>({
  id: isString,
  service: isString,
  createdAt: isString,
  preset: isPushPreset,
});

const isPushDeviceList: Guard<PushDevice[]> = arrayOf(isPushDevice);

const isPushKey: Guard<{ publicKey: string }> = objectOf<{ publicKey: string }>({
  publicKey: isString,
});

const BASE = "/api/push";

/** The steps the dialog walks through; "install" is iOS only, the other browsers push from a tab. */
export const PUSH_STEPS = ["install", "enable", "test", "done"] as const;
export type PushStep = (typeof PUSH_STEPS)[number];

export const STEP_LABELS: Record<PushStep, string> = {
  install: "Install",
  enable: "Turn on",
  test: "Test",
  done: "Done",
};

/** What this browser lets the dialog do, read once from `window`. */
export interface PushEnvironment {
  isSecureContext: boolean;
  hasServiceWorker: boolean;
  hasPushManager: boolean;
  permission: NotificationPermission | "unsupported";
  userAgent: string;
  maxTouchPoints: number;
  standalone: boolean;
}

/** Why push cannot start here, or "ready". */
export type PushSupport = "insecure" | "install-ios" | "unsupported" | "blocked" | "ready";

/** iPadOS asks for the desktop site, so it reads as a Mac with a touch screen. */
export function isIos(environment: Pick<PushEnvironment, "userAgent" | "maxTouchPoints">): boolean {
  return (
    /iPhone|iPad|iPod/.test(environment.userAgent) ||
    (environment.userAgent.includes("Macintosh") && environment.maxTouchPoints > 1)
  );
}

export function pushSupport(environment: PushEnvironment): PushSupport {
  if (!environment.isSecureContext) return "insecure";
  // iOS offers push only to a web app opened from the home screen.
  if (isIos(environment) && !environment.standalone) return "install-ios";
  if (!environment.hasServiceWorker || !environment.hasPushManager) return "unsupported";
  return environment.permission === "denied" ? "blocked" : "ready";
}

/** The current step, or null when push cannot work here at all. */
export function pushStep(
  support: PushSupport,
  subscribed: boolean,
  tested: boolean,
): PushStep | null {
  if (support === "install-ios") return "install";
  if (support !== "ready") return null;
  if (!subscribed) return "enable";
  return tested ? "done" : "test";
}

/** A readable name for the push service a device uses. */
export function serviceLabel(host: string): string {
  if (host === "fcm.googleapis.com") return "Chrome or Android";
  if (host.endsWith(".push.services.mozilla.com")) return "Firefox";
  if (host.endsWith(".notify.windows.com")) return "Edge or Windows";
  if (host.endsWith(".push.apple.com")) return "Safari or iPhone";
  return host;
}

/** The list with `device` in place of the one of the same id, or added at the end. */
export function upsertDevice(devices: readonly PushDevice[], device: PushDevice): PushDevice[] {
  return devices.some((other) => other.id === device.id)
    ? devices.map((other) => (other.id === device.id ? device : other))
    : [...devices, device];
}

/** The VAPID key as the bytes `pushManager.subscribe` takes everywhere, Safari included. */
export function base64UrlToBytes(value: string): Uint8Array<ArrayBuffer> {
  const base64 = value.replace(/-/g, "+").replace(/_/g, "/");
  const binary = atob(base64.padEnd(Math.ceil(base64.length / 4) * 4, "="));
  return Uint8Array.from(binary, (character) => character.charCodeAt(0));
}

/**
 * True when the browser subscribed with `publicKey`. After the server made new
 * keys, an old subscription is refused by the push service on every message.
 */
export function keyMatches(subscribedWith: ArrayBuffer | null, publicKey: string): boolean {
  if (subscribedWith === null) return false;
  const current = base64UrlToBytes(publicKey);
  const stored = new Uint8Array(subscribedWith);
  return stored.length === current.length && stored.every((byte, index) => byte === current[index]);
}

/** This browser's subscription, if it has one (never on plain http, where there is no service worker). */
export async function currentSubscription(): Promise<PushSubscription | null> {
  if (!("serviceWorker" in navigator)) return null;
  const registration = await navigator.serviceWorker.getRegistration("/");
  return (await registration?.pushManager.getSubscription()) ?? null;
}

/** The part of a browser subscription that sign-out needs. */
export type ForgettableSubscription = Pick<PushSubscription, "toJSON" | "unsubscribe">;

/**
 * Stops pushes to this browser at sign-out: the server forgets the device, the
 * browser drops its subscription. Best effort: neither failure may block the sign-out.
 */
export async function forgetDevice(subscription: ForgettableSubscription | null): Promise<void> {
  if (subscription === null) return;
  // The server knows a device by id only: sending the subscription again returns it.
  await addPushDevice(subscription.toJSON())
    .then((device) => removePushDevice(device.id))
    .catch(() => undefined);
  await subscription.unsubscribe().catch(() => undefined);
}

export async function getPushKey(): Promise<string> {
  const response = await ensureOk(await fetch(`${BASE}/key`, { cache: "no-store" }));
  return (await readJson(response, isPushKey)).publicKey;
}

export async function listPushDevices(): Promise<PushDevice[]> {
  const response = await ensureOk(await fetch(`${BASE}/subscriptions`, { cache: "no-store" }));
  return readJson(response, isPushDeviceList);
}

/** Sends the browser's own subscription; the same one again only refreshes it. */
export async function addPushDevice(subscription: PushSubscriptionJSON): Promise<PushDevice> {
  const response = await ensureOk(
    await fetch(`${BASE}/subscriptions`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(subscription),
    }),
  );
  return readJson(response, isPushDevice);
}

/**
 * Ties this browser's device to the session it now runs in, so "sign out other
 * sessions" or a password change here keeps its pushes. Adds no device: one
 * removed from another browser stays removed (the server answers 404).
 */
export async function rebindDevice(
  subscription: Pick<PushSubscription, "endpoint"> | null,
): Promise<void> {
  if (subscription === null) return;
  const response = await fetch(`${BASE}/rebind`, {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify({ endpoint: subscription.endpoint }),
  });
  if (response.status !== 404) await ensureOk(response);
}

export async function setPushPreset(id: string, preset: PushPreset): Promise<PushDevice> {
  const response = await ensureOk(
    await fetch(`${BASE}/subscriptions/${encodeURIComponent(id)}`, {
      method: "PUT",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ preset }),
    }),
  );
  return readJson(response, isPushDevice);
}

export async function removePushDevice(id: string): Promise<void> {
  await ensureOk(
    await fetch(`${BASE}/subscriptions/${encodeURIComponent(id)}`, { method: "DELETE" }),
  );
}

export async function testPushDevice(id: string): Promise<void> {
  await ensureOk(
    await fetch(`${BASE}/test`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ id }),
    }),
  );
}
