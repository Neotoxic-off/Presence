"use client";

import { useEffect, useEffectEvent, useState } from "react";
import { Plus, Send, Trash2 } from "lucide-react";

import { addWebhook, deleteWebhook, listWebhooks, testWebhook, type Webhook } from "@/lib/api";
import { toast } from "@/lib/toast";
import { Button } from "@/components/ui/button";
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from "@/components/ui/card";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";

/** Mirror backend/Notifications/WebhookStore.cs. */
const MAX_WEBHOOKS = 10;
const MAX_NAME_LENGTH = 40;
const MAX_URL_LENGTH = 512;

function messageOf(err: unknown): string {
  return err instanceof Error ? err.message : "Request failed";
}

interface WebhookRowProps {
  webhook: Webhook;
  index: number;
  onDeleted: (id: string) => void;
}

function WebhookRow({ webhook, index, onDeleted }: WebhookRowProps): React.JSX.Element {
  const [testing, setTesting] = useState(false);
  const [deleting, setDeleting] = useState(false);

  async function test(): Promise<void> {
    setTesting(true);
    try {
      await testWebhook(webhook.id);
      toast(`Test message sent to ${webhook.name}.`);
    } catch (err) {
      toast(`${webhook.name}: ${messageOf(err)}`);
    } finally {
      setTesting(false);
    }
  }

  async function remove(): Promise<void> {
    if (
      !window.confirm(
        `Delete the webhook '${webhook.name}'? Its channel stops getting notifications.`,
      )
    ) {
      return;
    }
    setDeleting(true);
    try {
      await deleteWebhook(webhook.id);
      onDeleted(webhook.id);
      toast(`Deleted ${webhook.name}.`);
    } catch (err) {
      toast(`${webhook.name}: ${messageOf(err)}`);
      setDeleting(false);
    }
  }

  return (
    <li
      className="animate-rise flex flex-wrap items-center gap-x-3 gap-y-2 px-3.5 py-3"
      style={{ "--i": index }}
    >
      <div className="min-w-0 flex-1">
        <p className="truncate font-semibold">{webhook.name}</p>
        <p className="truncate font-mono text-xs text-muted-foreground">{webhook.hint}</p>
      </div>
      <Button
        size="sm"
        variant="outline"
        pending={testing}
        onClick={() => {
          void test();
        }}
      >
        {!testing && <Send aria-hidden />} Test
      </Button>
      <Button
        size="sm"
        variant="destructive"
        pending={deleting}
        aria-label={`Delete ${webhook.name}`}
        onClick={() => {
          void remove();
        }}
      >
        {!deleting && <Trash2 aria-hidden />} Delete
      </Button>
    </li>
  );
}

/**
 * The Discord webhooks every notification goes to. A URL is sent once and
 * never shown again: the list only knows its name and a short hint.
 */
export function WebhooksPanel({
  onCountChange,
}: {
  /** Told how many webhooks there are once loaded and after each add or delete. */
  onCountChange?: (count: number) => void;
}): React.JSX.Element {
  const [webhooks, setWebhooks] = useState<Webhook[] | null>(null);
  const reportCount = useEffectEvent((count: number): void => {
    onCountChange?.(count);
  });
  const count = webhooks?.length ?? null;
  useEffect(() => {
    if (count !== null) reportCount(count);
  }, [count]);
  const [loadError, setLoadError] = useState<string | null>(null);
  const [name, setName] = useState("");
  const [url, setUrl] = useState("");
  const [formError, setFormError] = useState<string | null>(null);
  const [adding, setAdding] = useState(false);

  useEffect(() => {
    let cancelled = false;
    listWebhooks().then(
      (list) => {
        if (!cancelled) setWebhooks(list);
      },
      (err: unknown) => {
        if (!cancelled) setLoadError(messageOf(err));
      },
    );
    return (): void => {
      cancelled = true;
    };
  }, []);

  async function handleSubmit(event: React.SubmitEvent<HTMLFormElement>): Promise<void> {
    event.preventDefault();
    setAdding(true);
    setFormError(null);
    try {
      const added = await addWebhook(name.trim(), url.trim());
      setWebhooks((current) => [...(current ?? []), added]);
      setName("");
      setUrl("");
      toast(`Added ${added.name}. Send a test to check it.`);
    } catch (err) {
      setFormError(messageOf(err));
    } finally {
      setAdding(false);
    }
  }

  const full = (webhooks?.length ?? 0) >= MAX_WEBHOOKS;

  return (
    <Card>
      <CardHeader className="border-b border-divider px-3.5 py-3">
        <CardTitle className="text-sm font-semibold">Discord webhooks</CardTitle>
        <CardDescription>
          Every notification of every account goes to each webhook here (up to {MAX_WEBHOOKS}), and
          to the bell in the header. A URL is never shown again once saved.
        </CardDescription>
      </CardHeader>

      {loadError && (
        <p
          role="alert"
          className="border-b border-divider px-3.5 py-3 text-[13px] text-destructive"
        >
          {loadError}
        </p>
      )}

      {webhooks?.length === 0 && (
        <p className="border-b border-divider px-3.5 py-6 text-center text-[13px] text-muted-foreground">
          No webhook yet: notifications only show under the bell.
        </p>
      )}

      {webhooks && webhooks.length > 0 && (
        <ul className="divide-y divide-divider border-b border-divider">
          {webhooks.map((webhook, index) => (
            <WebhookRow
              key={webhook.id}
              webhook={webhook}
              index={index}
              onDeleted={(id) => {
                setWebhooks((current) => current?.filter((entry) => entry.id !== id) ?? null);
              }}
            />
          ))}
        </ul>
      )}

      <CardContent className="p-3.5">
        <form
          onSubmit={(event) => {
            void handleSubmit(event);
          }}
          className="flex flex-col gap-3 sm:flex-row sm:items-end"
        >
          <div className="space-y-1.5 sm:w-48">
            <Label htmlFor="webhook-name">Name</Label>
            <Input
              id="webhook-name"
              value={name}
              onChange={(event) => {
                setName(event.target.value);
              }}
              placeholder="e.g. #presence"
              maxLength={MAX_NAME_LENGTH}
              autoComplete="off"
              required
            />
          </div>
          <div className="min-w-0 flex-1 space-y-1.5">
            <Label htmlFor="webhook-url">Webhook URL</Label>
            <Input
              id="webhook-url"
              type="url"
              value={url}
              onChange={(event) => {
                setUrl(event.target.value);
              }}
              placeholder="https://discord.com/api/webhooks/…"
              maxLength={MAX_URL_LENGTH}
              autoComplete="off"
              spellCheck={false}
              required
            />
          </div>
          <Button type="submit" variant="primary" pending={adding} disabled={full}>
            {!adding && <Plus aria-hidden />} Add webhook
          </Button>
        </form>
        {formError && (
          <p role="alert" className="mt-2 text-[13px] text-destructive">
            {formError}
          </p>
        )}
        {full && (
          <p className="mt-2 text-[13px] text-muted-foreground">
            {MAX_WEBHOOKS} webhooks is the limit: delete one to add another.
          </p>
        )}
      </CardContent>
    </Card>
  );
}
