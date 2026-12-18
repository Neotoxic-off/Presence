import type { DeliveryStatus, IntegrationKind, NewIntegration, Webhook } from "@/lib/api";
import { formatRelativeTime } from "@/lib/format";

/** Mirror backend/Notifications/WebhookStore.cs and WebhookRules.cs. */
export const MAX_INTEGRATIONS = 10;
export const MAX_NAME_LENGTH = 40;
const MAX_URL_LENGTH = 512;
const MAX_TOKEN_LENGTH = 128;

export type FieldKey = "url" | "token" | "chatId" | "topic" | "userKey";

export interface IntegrationField {
  readonly key: FieldKey;
  readonly label: string;
  readonly placeholder: string;
  /** Where to find the value, shown under the input. */
  readonly help: string;
  /** "password" hides a token while typed; URLs with a token stay visible to be checked. */
  readonly type: "url" | "text" | "password";
  readonly maxLength: number;
  readonly optional?: boolean;
  /** Prefilled value, e.g. the public ntfy server. */
  readonly initial?: string;
}

export interface IntegrationService {
  readonly kind: IntegrationKind;
  readonly label: string;
  /** One line under the label in the picker. */
  readonly tagline: string;
  readonly fields: readonly IntegrationField[];
  /** Only the generic webhook can sign its requests. */
  readonly canSign: boolean;
}

function urlField(placeholder: string, help: string, label = "Webhook URL"): IntegrationField {
  return { key: "url", label, placeholder, help, type: "url", maxLength: MAX_URL_LENGTH };
}

function tokenField(label: string, placeholder: string, help: string): IntegrationField {
  return { key: "token", label, placeholder, help, type: "password", maxLength: MAX_TOKEN_LENGTH };
}

/** The services an integration can post to, in picker order. */
export const SERVICES: readonly IntegrationService[] = [
  {
    kind: "discord",
    label: "Discord",
    tagline: "Rich embeds in a channel",
    canSign: false,
    fields: [
      urlField(
        "https://discord.com/api/webhooks/…",
        "Channel settings → Integrations → Webhooks → New Webhook → Copy Webhook URL.",
      ),
    ],
  },
  {
    kind: "slack",
    label: "Slack",
    tagline: "Incoming webhook, Block Kit",
    canSign: false,
    fields: [
      urlField(
        "https://hooks.slack.com/services/…",
        "api.slack.com/apps → your app → Incoming Webhooks → Add New Webhook to Workspace.",
      ),
    ],
  },
  {
    kind: "teams",
    label: "Microsoft Teams",
    tagline: "Workflows webhook, Adaptive Card",
    canSign: false,
    fields: [
      urlField(
        "https://….logic.azure.com/workflows/…",
        "In the channel: ⋯ → Workflows → “Post to a channel when a webhook request is received”, then copy the URL it gives.",
      ),
    ],
  },
  {
    kind: "telegram",
    label: "Telegram",
    tagline: "A bot posts to a chat",
    canSign: false,
    fields: [
      tokenField(
        "Bot token",
        "123456789:AA…",
        "Message @BotFather, send /newbot and copy the token it answers.",
      ),
      {
        key: "chatId",
        label: "Chat id",
        placeholder: "-1001234567890 or @channel",
        help: "Message your bot, then open api.telegram.org/bot<token>/getUpdates and copy chat.id. Groups start with -100.",
        type: "text",
        maxLength: 33,
      },
    ],
  },
  {
    kind: "ntfy",
    label: "ntfy",
    tagline: "Push to phone, self-hostable",
    canSign: false,
    fields: [
      {
        ...urlField(
          "https://ntfy.sh",
          "ntfy.sh or your own server; http is fine on your LAN.",
          "Server",
        ),
        initial: "https://ntfy.sh",
      },
      {
        key: "topic",
        label: "Topic",
        placeholder: "presence-x7k2q",
        help: "Subscribe to it in the ntfy app. On ntfy.sh anyone who knows the topic can read it: pick one hard to guess.",
        type: "text",
        maxLength: 64,
      },
      {
        ...tokenField(
          "Access token",
          "tk_…",
          "Only for a protected topic: Account → Access tokens.",
        ),
        optional: true,
      },
    ],
  },
  {
    kind: "gotify",
    label: "Gotify",
    tagline: "Self-hosted push server",
    canSign: false,
    fields: [
      urlField("http://gotify.lan:8080", "Your Gotify server; http is fine on your LAN.", "Server"),
      tokenField("App token", "AbCdEf.123", "Gotify → Apps → Create application → copy its token."),
    ],
  },
  {
    kind: "pushover",
    label: "Pushover",
    tagline: "Push to phone and desktop",
    canSign: false,
    fields: [
      tokenField(
        "API token",
        "azGDORePK8gMaC0QOYAMyEEuzJnyUi",
        "pushover.net → Create an Application/API Token → copy its API token.",
      ),
      {
        key: "userKey",
        label: "User key",
        placeholder: "uQiRzpo4DXghDmr9QzzfQu27cmVRsG",
        help: "Shown at the top of your pushover.net dashboard (or use a group key).",
        type: "password",
        maxLength: 30,
      },
    ],
  },
  {
    kind: "generic",
    label: "Webhook",
    tagline: "JSON POST to any URL",
    canSign: true,
    fields: [
      urlField(
        "https://example.com/presence",
        "Any endpoint that accepts a JSON POST; http is fine on your LAN. The payload is described in the README.",
        "URL",
      ),
    ],
  },
  {
    kind: "heartbeat",
    label: "Heartbeat",
    tagline: "Ping an uptime monitor every 5 min",
    canSign: false,
    fields: [
      urlField(
        "https://hc-ping.com/…",
        "A ping URL from Healthchecks.io, an Uptime Kuma push monitor or Better Stack. It hears from Presence every 5 minutes and alerts you when that stops; set its period to 5 minutes. No notification goes there.",
        "Ping URL",
      ),
    ],
  },
];

export function serviceOf(kind: IntegrationKind): IntegrationService {
  const service = SERVICES.find((candidate) => candidate.kind === kind);
  if (!service) {
    throw new Error(`Unknown integration kind: ${kind}`);
  }
  return service;
}

export type FieldValues = Partial<Record<FieldKey, string>>;

/** The prefilled values of a service's form. */
export function initialValues(kind: IntegrationKind): FieldValues {
  return Object.fromEntries(
    serviceOf(kind)
      .fields.filter((field) => field.initial !== undefined)
      .map((field) => [field.key, field.initial]),
  );
}

/** The request for a new integration: only its service's fields, trimmed, blanks left out. */
export function requestOf(
  kind: IntegrationKind,
  name: string,
  values: FieldValues,
  signed: boolean,
): NewIntegration {
  const request: NewIntegration = { kind, name: name.trim() };
  for (const field of serviceOf(kind).fields) {
    const value = values[field.key]?.trim();
    if (value) {
      request[field.key] = value;
    }
  }
  if (serviceOf(kind).canSign && signed) {
    request.signed = true;
  }
  return request;
}

/** The id of an integration's row in Settings: Home and Fleet link to it. */
export function integrationAnchor(id: string): string {
  return `integration-row-${id}`;
}

export function integrationHref(id: string): string {
  return `/settings#${integrationAnchor(id)}`;
}

/** Enabled and its last post failed: a human has to fix the URL, token or service. */
export function isFailing(integration: Pick<Webhook, "enabled" | "lastDelivery">): boolean {
  return integration.enabled && integration.lastDelivery?.ok === false;
}

export interface DeliveryLabel {
  readonly tone: "ok" | "failed" | "none";
  readonly text: string;
}

/** "Delivered 5 min ago", "Failed 2 min ago · HTTP 404" or "No delivery yet". */
export function deliveryLabel(status: DeliveryStatus | null, now: Date): DeliveryLabel {
  if (!status) {
    return { tone: "none", text: "No delivery yet" };
  }
  const when = formatRelativeTime(status.at, now);
  if (status.ok) {
    return { tone: "ok", text: `Delivered ${when}` };
  }
  return { tone: "failed", text: `Failed ${when}${status.error ? ` · ${status.error}` : ""}` };
}

/**
 * The tile an arrow key moves to in a grid of `count` tiles laid out in
 * `columns` columns, or null for a key that does not move. Stops at the edges.
 */
export function gridMove(
  index: number,
  key: string,
  count: number,
  columns: number,
): number | null {
  const last = count - 1;
  switch (key) {
    case "ArrowRight":
      return Math.min(index + 1, last);
    case "ArrowLeft":
      return Math.max(index - 1, 0);
    case "ArrowDown":
      return index + columns <= last ? index + columns : index;
    case "ArrowUp":
      return index - columns >= 0 ? index - columns : index;
    case "Home":
      return 0;
    case "End":
      return last;
    default:
      return null;
  }
}
