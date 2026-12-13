"use client";

import { useEffect, useState } from "react";
import { KeySquare, Trash2 } from "lucide-react";

import {
  type ApiToken,
  createApiToken,
  DEFAULT_EXPIRY_DAYS,
  EXPIRY_DAYS,
  listApiTokens,
  type NewApiToken,
  revokeApiToken,
  tokenRoles,
} from "@/lib/api-tokens";
import { toast } from "@/lib/toast";
import { isRole, type Role } from "@/lib/users";
import { Button } from "@/components/ui/button";
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from "@/components/ui/card";
import { Dialog } from "@/components/ui/dialog";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { SecretField } from "@/components/secret-field";
import { useMe } from "@/components/session-gate";

const SELECT_CLASS =
  "h-9 rounded-md border border-input bg-background px-2 text-sm text-foreground hover:border-meter disabled:cursor-not-allowed disabled:opacity-50";

function messageOf(err: unknown): string {
  return err instanceof Error ? err.message : "Request failed";
}

function dateOf(iso: string | null): string {
  return iso === null ? "never" : new Date(iso).toLocaleDateString();
}

function NewTokenForm({
  onCreated,
}: {
  onCreated: (created: NewApiToken) => void;
}): React.JSX.Element {
  const roles = tokenRoles(useMe()?.role);
  const [name, setName] = useState("");
  const [role, setRole] = useState<Role>("Operator");
  const [days, setDays] = useState<number>(DEFAULT_EXPIRY_DAYS);
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  async function handleSubmit(event: React.SubmitEvent<HTMLFormElement>): Promise<void> {
    event.preventDefault();
    setBusy(true);
    setError(null);
    try {
      onCreated(await createApiToken(name.trim(), role, days));
      setName("");
    } catch (err) {
      setError(messageOf(err));
    } finally {
      setBusy(false);
    }
  }

  return (
    <form
      onSubmit={(event) => {
        void handleSubmit(event);
      }}
      className="space-y-3 border-t border-divider px-3.5 py-4"
    >
      <div className="flex flex-wrap items-end gap-3">
        <div className="flex min-w-48 flex-1 flex-col gap-2">
          <Label htmlFor="new-token-name">Name</Label>
          <Input
            id="new-token-name"
            autoComplete="off"
            maxLength={64}
            placeholder="e.g. Home Assistant"
            value={name}
            onChange={(event) => {
              setName(event.target.value);
            }}
            required
          />
        </div>
        <div className="flex flex-col gap-2">
          <Label htmlFor="new-token-role">Role</Label>
          <select
            id="new-token-role"
            className={SELECT_CLASS}
            value={role}
            onChange={(event) => {
              if (isRole(event.target.value)) setRole(event.target.value);
            }}
          >
            {roles.map((option) => (
              <option key={option} value={option}>
                {option}
              </option>
            ))}
          </select>
        </div>
        <div className="flex flex-col gap-2">
          <Label htmlFor="new-token-expiry">Expires in</Label>
          <select
            id="new-token-expiry"
            className={SELECT_CLASS}
            value={days}
            onChange={(event) => {
              setDays(Number(event.target.value));
            }}
          >
            {EXPIRY_DAYS.map((option) => (
              <option key={option} value={option}>
                {option} days
              </option>
            ))}
          </select>
        </div>
        <Button type="submit" variant="primary" pending={busy}>
          {!busy && <KeySquare aria-hidden />} Create token
        </Button>
      </div>
      {error && (
        <p role="alert" className="text-[13px] text-destructive">
          {error}
        </p>
      )}
    </form>
  );
}

function TokenRow({
  token,
  showOwner,
  onRevoked,
}: {
  token: ApiToken;
  showOwner: boolean;
  onRevoked: (id: string) => void;
}): React.JSX.Element {
  const [busy, setBusy] = useState(false);

  async function revoke(): Promise<void> {
    if (!window.confirm(`Revoke "${token.name}"? Scripts using it stop at once.`)) return;
    setBusy(true);
    try {
      await revokeApiToken(token.id);
      onRevoked(token.id);
      toast(`Revoked ${token.name}.`);
    } catch (err) {
      toast(`${token.name}: ${messageOf(err)}`);
    } finally {
      setBusy(false);
    }
  }

  return (
    <li className="flex flex-wrap items-center gap-x-3 gap-y-2 px-3.5 py-3">
      <div className="min-w-0 flex-1">
        <p className="truncate font-semibold">
          {token.name}
          <span className="font-normal text-muted-foreground">
            {" "}
            · {token.role} · …{token.tail}
            {showOwner && ` · ${token.username}`}
          </span>
        </p>
        <p className="text-xs text-muted-foreground">
          Created {dateOf(token.createdAt)} · last used {dateOf(token.lastUsedAt)} · expires{" "}
          {dateOf(token.expiresAt)}
        </p>
      </div>
      <Button
        size="sm"
        variant="destructive"
        aria-label={`Revoke ${token.name}`}
        pending={busy}
        onClick={() => {
          void revoke();
        }}
      >
        {!busy && <Trash2 aria-hidden />} Revoke
      </Button>
    </li>
  );
}

/** Settings → API tokens: for scripts, sent as `Authorization: Bearer prs_…`. */
export function ApiTokensPanel(): React.JSX.Element {
  const me = useMe();
  const [tokens, setTokens] = useState<ApiToken[] | null>(null);
  const [loadError, setLoadError] = useState<string | null>(null);
  const [created, setCreated] = useState<NewApiToken | null>(null);

  useEffect(() => {
    let cancelled = false;
    listApiTokens().then(
      (list) => {
        if (!cancelled) setTokens(list);
      },
      (err: unknown) => {
        if (!cancelled) setLoadError(messageOf(err));
      },
    );
    return (): void => {
      cancelled = true;
    };
  }, []);

  return (
    <Card>
      <CardHeader className="border-b border-divider px-3.5 py-3">
        <CardTitle className="text-sm font-semibold">API tokens</CardTitle>
        <CardDescription>
          For scripts: send <code>Authorization: Bearer prs_…</code>. A token never does more than
          you can, and stops when your password or role changes.
        </CardDescription>
      </CardHeader>
      <CardContent className="p-0">
        {loadError && <p className="px-3.5 py-3 text-[13px] text-destructive">{loadError}</p>}
        {tokens?.length === 0 && (
          <p className="px-3.5 py-3 text-[13px] text-muted-foreground">No token yet.</p>
        )}
        {tokens && tokens.length > 0 && (
          <ul className="divide-y divide-divider">
            {tokens.map((token) => (
              <TokenRow
                key={token.id}
                token={token}
                showOwner={token.userId !== me?.id}
                onRevoked={(id) => {
                  setTokens((current) => current?.filter((other) => other.id !== id) ?? null);
                }}
              />
            ))}
          </ul>
        )}
        <NewTokenForm
          onCreated={(result) => {
            setTokens((current) => [result.apiToken, ...(current ?? [])]);
            setCreated(result);
          }}
        />
      </CardContent>
      {created && (
        <Dialog
          title={`API token ${created.apiToken.name}`}
          description="Shown this once: Presence keeps only its hash."
          onClose={() => {
            setCreated(null);
          }}
        >
          <SecretField label="API token" value={created.token} />
        </Dialog>
      )}
    </Card>
  );
}
