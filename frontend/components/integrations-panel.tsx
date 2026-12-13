"use client";

import { useEffect, useEffectEvent, useRef, useState } from "react";
import { Check, Copy, Plus, Send, Trash2, X } from "lucide-react";

import {
  addWebhook,
  deleteWebhook,
  listWebhooks,
  testWebhook,
  updateWebhook,
  type IntegrationKind,
  type Webhook,
} from "@/lib/api";
import {
  deliveryLabel,
  gridMove,
  initialValues,
  MAX_INTEGRATIONS,
  MAX_NAME_LENGTH,
  requestOf,
  serviceOf,
  SERVICES,
  type FieldValues,
} from "@/lib/integrations";
import { toast } from "@/lib/toast";
import { cn } from "@/lib/utils";
import { IntegrationIcon } from "@/components/integration-icons";
import { Button } from "@/components/ui/button";
import { Card, CardDescription, CardHeader, CardTitle } from "@/components/ui/card";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";

function messageOf(err: unknown): string {
  return err instanceof Error ? err.message : "Request failed";
}

/** Sends a test and says how it went; true when the service accepted it. */
async function sendTest(integration: Webhook): Promise<boolean> {
  try {
    await testWebhook(integration.id);
    toast(`Test message sent to ${integration.name}.`);
    return true;
  } catch (err) {
    toast(`${integration.name}: ${messageOf(err)}`);
    return false;
  }
}

const TONE_CLASS = {
  ok: "text-muted-foreground",
  failed: "text-destructive",
  none: "text-muted-foreground",
} as const;

interface IntegrationRowProps {
  readonly integration: Webhook;
  readonly index: number;
  readonly now: Date;
  readonly onChanged: (integration: Webhook) => void;
  readonly onTested: () => void;
  readonly onDeleted: (id: string) => void;
}

function IntegrationRow({
  integration,
  index,
  now,
  onChanged,
  onTested,
  onDeleted,
}: IntegrationRowProps): React.JSX.Element {
  const [busy, setBusy] = useState<"test" | "toggle" | "delete" | null>(null);
  const service = serviceOf(integration.kind);
  const status = deliveryLabel(integration.lastDelivery, now);

  async function test(): Promise<void> {
    setBusy("test");
    await sendTest(integration);
    onTested();
    setBusy(null);
  }

  async function toggle(enabled: boolean): Promise<void> {
    setBusy("toggle");
    try {
      onChanged(await updateWebhook(integration.id, { enabled }));
    } catch (err) {
      toast(`${integration.name}: ${messageOf(err)}`);
    } finally {
      setBusy(null);
    }
  }

  async function remove(): Promise<void> {
    if (
      !window.confirm(`Delete '${integration.name}'? It stops getting notifications right away.`)
    ) {
      return;
    }
    setBusy("delete");
    try {
      await deleteWebhook(integration.id);
      onDeleted(integration.id);
      toast(`Deleted ${integration.name}.`);
    } catch (err) {
      toast(`${integration.name}: ${messageOf(err)}`);
      setBusy(null);
    }
  }

  return (
    <li
      className="animate-rise flex flex-wrap items-center gap-x-3.5 gap-y-2 px-3.5 py-3"
      style={{ "--i": index }}
    >
      <span
        className={cn(
          "grid size-10 shrink-0 place-items-center rounded-full bg-secondary text-foreground transition-opacity duration-base",
          !integration.enabled && "opacity-40",
        )}
      >
        <IntegrationIcon kind={integration.kind} className="size-[18px]" />
      </span>
      <div className="min-w-0 flex-1">
        <p className="truncate font-semibold">
          {integration.name}
          <span className="ml-2 text-xs font-normal text-muted-foreground">{service.label}</span>
        </p>
        <p className="truncate font-mono text-xs text-muted-foreground">{integration.hint}</p>
        <p
          className={cn("mt-0.5 flex items-center gap-1.5 text-xs", TONE_CLASS[status.tone])}
          aria-live="polite"
        >
          {status.tone === "ok" && <span aria-hidden className="size-1.5 rounded-full bg-mint" />}
          {status.tone === "failed" && (
            <span aria-hidden className="size-1.5 rounded-full bg-destructive" />
          )}
          {integration.enabled ? status.text : `Paused · ${status.text}`}
        </p>
      </div>
      <label className="flex cursor-pointer items-center gap-2 text-[13px] text-muted-foreground">
        <input
          type="checkbox"
          role="switch"
          checked={integration.enabled}
          disabled={busy === "toggle"}
          onChange={(event) => void toggle(event.target.checked)}
          aria-label={`Send notifications to ${integration.name}`}
          className="relative h-5 w-9 shrink-0 cursor-pointer appearance-none rounded-full bg-quiet transition-colors duration-fast before:absolute before:top-0.5 before:left-0.5 before:size-4 before:rounded-full before:bg-muted-foreground before:transition-transform before:duration-base before:ease-out-expo checked:bg-foreground/90 checked:before:translate-x-4 checked:before:bg-background focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-ring"
        />
        <span aria-hidden>{integration.enabled ? "On" : "Off"}</span>
      </label>
      <Button
        size="sm"
        variant="outline"
        pending={busy === "test"}
        onClick={() => void test()}
        aria-label={`Send a test to ${integration.name}`}
      >
        {busy !== "test" && <Send aria-hidden />} Test
      </Button>
      <Button
        size="sm"
        variant="destructive"
        pending={busy === "delete"}
        aria-label={`Delete ${integration.name}`}
        onClick={() => void remove()}
      >
        {busy !== "delete" && <Trash2 aria-hidden />} Delete
      </Button>
    </li>
  );
}

interface IntegrationFormProps {
  readonly kind: IntegrationKind;
  readonly onAdded: (integration: Webhook) => void;
  readonly onCancel: () => void;
}

/** The fields of one service only, each with where to find its value. */
function IntegrationForm({ kind, onAdded, onCancel }: IntegrationFormProps): React.JSX.Element {
  const service = serviceOf(kind);
  const [name, setName] = useState(service.label);
  const [values, setValues] = useState<FieldValues>(() => initialValues(kind));
  const [signed, setSigned] = useState(true);
  const [error, setError] = useState<string | null>(null);
  const [saving, setSaving] = useState(false);

  async function handleSubmit(event: React.SubmitEvent<HTMLFormElement>): Promise<void> {
    event.preventDefault();
    setSaving(true);
    setError(null);
    try {
      onAdded(await addWebhook(requestOf(kind, name, values, signed)));
    } catch (err) {
      setError(messageOf(err));
      setSaving(false);
    }
  }

  return (
    <form
      onSubmit={(event) => void handleSubmit(event)}
      aria-label={`New ${service.label} integration`}
      className="animate-rise mt-4 flex flex-col gap-3.5 rounded-[18px] border border-border bg-background/40 p-4"
    >
      <div className="flex items-center gap-2.5">
        <IntegrationIcon kind={kind} className="size-5" />
        <h3 className="font-semibold">New {service.label} integration</h3>
      </div>

      <div className="space-y-1.5 sm:max-w-xs">
        <Label htmlFor="integration-name">Name</Label>
        <Input
          id="integration-name"
          value={name}
          onChange={(event) => {
            setName(event.target.value);
          }}
          maxLength={MAX_NAME_LENGTH}
          autoComplete="off"
          required
        />
      </div>

      {service.fields.map((field) => (
        <div key={field.key} className="max-w-2xl space-y-1.5">
          <Label htmlFor={`integration-${field.key}`}>
            {field.label}
            {field.optional && (
              <span className="ml-1.5 font-normal text-muted-foreground">optional</span>
            )}
          </Label>
          <Input
            id={`integration-${field.key}`}
            type={field.type}
            value={values[field.key] ?? ""}
            onChange={(event) => {
              setValues((current) => ({ ...current, [field.key]: event.target.value }));
            }}
            placeholder={field.placeholder}
            maxLength={field.maxLength}
            autoComplete="off"
            spellCheck={false}
            required={!field.optional}
            aria-describedby={`integration-${field.key}-help`}
            className="font-mono text-[13px]"
          />
          <p id={`integration-${field.key}-help`} className="text-xs text-muted-foreground">
            {field.help}
          </p>
        </div>
      ))}

      {service.canSign && (
        <label className="flex items-start gap-2 text-[13px] text-muted-foreground">
          <input
            type="checkbox"
            checked={signed}
            onChange={(event) => {
              setSigned(event.target.checked);
            }}
            className="mt-0.5 size-4 shrink-0 accent-[var(--foreground)]"
          />
          <span>
            Sign each request with{" "}
            <code className="font-mono text-xs">X-Presence-Signature: sha256=…</code>, an
            HMAC-SHA256 of the body. The secret is shown once, right after adding.
          </span>
        </label>
      )}

      {error && (
        <p role="alert" className="text-[13px] text-destructive">
          {error}
        </p>
      )}

      <div className="flex flex-wrap gap-2">
        <Button type="submit" variant="primary" pending={saving}>
          {!saving && <Plus aria-hidden />} Add {service.label}
        </Button>
        <Button type="button" variant="ghost" onClick={onCancel}>
          Cancel
        </Button>
      </div>
    </form>
  );
}

interface ServicePickerProps {
  readonly onAdded: (integration: Webhook) => void;
  readonly onCancel: () => void;
}

/** A grid of service tiles: arrow keys move between them, Enter or Space picks one. */
function ServicePicker({ onAdded, onCancel }: ServicePickerProps): React.JSX.Element {
  const [kind, setKind] = useState<IntegrationKind | null>(null);
  const [focused, setFocused] = useState(0);
  const grid = useRef<HTMLDivElement>(null);

  useEffect(() => {
    grid.current?.querySelector("button")?.focus();
  }, []);

  function handleKeyDown(event: React.KeyboardEvent<HTMLButtonElement>, index: number): void {
    const element = grid.current;
    if (!element) {
      return;
    }
    const columns = getComputedStyle(element).gridTemplateColumns.split(" ").length;
    const next = gridMove(index, event.key, SERVICES.length, columns);
    if (next === null) {
      return;
    }
    event.preventDefault();
    setFocused(next);
    element.querySelectorAll("button")[next]?.focus();
  }

  return (
    <div className="animate-fade border-b border-divider px-3.5 py-4">
      <div className="mb-3 flex items-center justify-between gap-3">
        <p
          id="service-picker-label"
          className="text-xs font-semibold tracking-[0.14em] text-shelf uppercase"
        >
          Choose a service
        </p>
        <Button size="icon" variant="ghost" onClick={onCancel} aria-label="Close">
          <X aria-hidden />
        </Button>
      </div>
      <div
        ref={grid}
        role="group"
        aria-labelledby="service-picker-label"
        className="grid grid-cols-2 gap-2.5 sm:grid-cols-4"
      >
        {SERVICES.map((service, index) => (
          <button
            key={service.kind}
            type="button"
            aria-pressed={kind === service.kind}
            tabIndex={index === focused ? 0 : -1}
            onKeyDown={(event) => {
              handleKeyDown(event, index);
            }}
            onClick={() => {
              setFocused(index);
              setKind(service.kind);
            }}
            style={{ "--i": index }}
            className="group animate-rise flex flex-col items-start gap-3 rounded-[18px] border border-border bg-secondary/40 p-3.5 text-left transition duration-base ease-out-expo hover:-translate-y-0.5 hover:bg-secondary focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-ring motion-safe:active:scale-[.98] aria-pressed:border-foreground/50 aria-pressed:bg-secondary"
          >
            <span className="grid size-10 place-items-center rounded-full bg-background/60 text-muted-foreground transition-colors duration-base group-hover:text-foreground group-aria-pressed:text-foreground">
              <IntegrationIcon kind={service.kind} className="size-5" />
            </span>
            <span>
              <span className="block text-sm font-semibold">{service.label}</span>
              <span className="block text-xs text-muted-foreground">{service.tagline}</span>
            </span>
          </button>
        ))}
      </div>
      {kind && <IntegrationForm key={kind} kind={kind} onAdded={onAdded} onCancel={onCancel} />}
    </div>
  );
}

interface AddedNoticeProps {
  readonly integration: Webhook;
  readonly onTested: () => void;
  readonly onDismiss: () => void;
}

/** Right after adding: a test button, and the one-time signing secret of a signed webhook. */
function AddedNotice({ integration, onTested, onDismiss }: AddedNoticeProps): React.JSX.Element {
  const [testing, setTesting] = useState(false);
  const [copied, setCopied] = useState(false);
  const secret = integration.signingSecret;

  async function test(): Promise<void> {
    setTesting(true);
    await sendTest(integration);
    onTested();
    setTesting(false);
  }

  async function copy(value: string): Promise<void> {
    try {
      await navigator.clipboard.writeText(value);
      setCopied(true);
    } catch {
      toast("Could not copy: select the secret and copy it by hand.");
    }
  }

  return (
    <div
      role="status"
      className="animate-pop flex flex-col gap-3 border-b border-divider bg-secondary/30 px-3.5 py-3.5"
    >
      <div className="flex flex-wrap items-center gap-3">
        <IntegrationIcon kind={integration.kind} className="size-5" />
        <p className="min-w-0 flex-1 text-sm">
          <span className="font-semibold">{integration.name}</span> added. Send a test to check it.
        </p>
        <Button size="sm" variant="outline" pending={testing} onClick={() => void test()}>
          {!testing && <Send aria-hidden />} Send test
        </Button>
        <Button size="sm" variant="ghost" onClick={onDismiss}>
          Done
        </Button>
      </div>
      {secret && (
        <div className="flex flex-col gap-1.5">
          <p className="text-xs text-muted-foreground">
            Signing secret: copy it now, it is not shown again.
          </p>
          <div className="flex items-center gap-2">
            <code className="min-w-0 flex-1 truncate rounded-md border border-border bg-background px-2.5 py-1.5 font-mono text-xs select-all">
              {secret}
            </code>
            <Button
              size="sm"
              variant="outline"
              onClick={() => void copy(secret)}
              aria-label="Copy the signing secret"
            >
              {copied ? <Check aria-hidden /> : <Copy aria-hidden />}
              {copied ? "Copied" : "Copy"}
            </Button>
          </div>
        </div>
      )}
    </div>
  );
}

/**
 * The integrations every notification goes to: Discord, Slack, Teams,
 * Telegram, ntfy, Gotify, Pushover or any webhook. A secret is sent once
 * and never shown again: the list only knows a name and a short hint.
 */
export function IntegrationsPanel({
  onCountChange,
}: {
  /** Told how many integrations there are once loaded and after each add or delete. */
  onCountChange?: (count: number) => void;
}): React.JSX.Element {
  const [integrations, setIntegrations] = useState<Webhook[] | null>(null);
  const reportCount = useEffectEvent((count: number): void => {
    onCountChange?.(count);
  });
  const count = integrations?.length ?? null;
  useEffect(() => {
    if (count !== null) reportCount(count);
  }, [count]);
  const [loadError, setLoadError] = useState<string | null>(null);
  const [picking, setPicking] = useState(false);
  const [added, setAdded] = useState<Webhook | null>(null);
  const now = new Date();

  function reload(): void {
    listWebhooks().then(setIntegrations, (err: unknown) => {
      setLoadError(messageOf(err));
    });
  }

  useEffect(() => {
    let cancelled = false;
    listWebhooks().then(
      (list) => {
        if (!cancelled) setIntegrations(list);
      },
      (err: unknown) => {
        if (!cancelled) setLoadError(messageOf(err));
      },
    );
    return (): void => {
      cancelled = true;
    };
  }, []);

  const full = (integrations?.length ?? 0) >= MAX_INTEGRATIONS;

  return (
    <Card>
      <CardHeader className="flex-row flex-wrap items-start justify-between gap-3 border-b border-divider px-3.5 py-3">
        <div className="min-w-0 flex-1 space-y-1">
          <CardTitle className="text-sm font-semibold">Integrations</CardTitle>
          <CardDescription>
            Every notification of every account goes to each enabled integration here (up to{" "}
            {MAX_INTEGRATIONS}), and to the bell in the header. A URL or token is never shown again
            once saved.
          </CardDescription>
        </div>
        {!picking && (
          <Button
            size="sm"
            variant="primary"
            disabled={full}
            onClick={() => {
              setAdded(null);
              setPicking(true);
            }}
          >
            <Plus aria-hidden /> Add integration
          </Button>
        )}
      </CardHeader>

      {loadError && (
        <p
          role="alert"
          className="border-b border-divider px-3.5 py-3 text-[13px] text-destructive"
        >
          {loadError}
        </p>
      )}

      {picking && (
        <ServicePicker
          onAdded={(integration) => {
            setIntegrations((current) => [...(current ?? []), integration]);
            setAdded(integration);
            setPicking(false);
          }}
          onCancel={() => {
            setPicking(false);
          }}
        />
      )}

      {added && (
        <AddedNotice
          integration={added}
          onTested={reload}
          onDismiss={() => {
            setAdded(null);
          }}
        />
      )}

      {integrations?.length === 0 && !picking && (
        <p className="px-3.5 py-6 text-center text-[13px] text-muted-foreground">
          No integration yet: notifications only show under the bell.
        </p>
      )}

      {integrations && integrations.length > 0 && (
        <ul className="divide-y divide-divider">
          {integrations.map((integration, index) => (
            <IntegrationRow
              key={integration.id}
              integration={integration}
              index={index}
              now={now}
              onChanged={(changed) => {
                setIntegrations(
                  (current) =>
                    current?.map((entry) => (entry.id === changed.id ? changed : entry)) ?? null,
                );
              }}
              onTested={reload}
              onDeleted={(id) => {
                setIntegrations((current) => current?.filter((entry) => entry.id !== id) ?? null);
                setAdded((current) => (current?.id === id ? null : current));
              }}
            />
          ))}
        </ul>
      )}

      {full && (
        <p className="border-t border-divider px-3.5 py-3 text-[13px] text-muted-foreground">
          {MAX_INTEGRATIONS} integrations is the limit: delete one to add another.
        </p>
      )}
    </Card>
  );
}
