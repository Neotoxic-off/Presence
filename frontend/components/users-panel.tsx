"use client";

import { useEffect, useState } from "react";
import { KeyRound, UserPlus } from "lucide-react";

import {
  createUser,
  deleteUser,
  listAccounts,
  listUsers,
  resetUserPassword,
  updateUser,
} from "@/lib/api";
import { toast } from "@/lib/toast";
import { cn } from "@/lib/utils";
import {
  inviteMessage,
  isLastAdmin,
  ROLE_DESCRIPTIONS,
  ROLES,
  isRole,
  type Role,
  type TemporaryPassword,
  type User,
  usernameProblem,
} from "@/lib/users";
import { Button } from "@/components/ui/button";
import { Dialog } from "@/components/ui/dialog";
import { EmptyState } from "@/components/ui/empty-state";
import { InfoTip } from "@/components/ui/info-tip";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { RelativeTime } from "@/components/ui/relative-time";
import { RemoveButton } from "@/components/ui/remove-button";
import { Select } from "@/components/ui/select";
import { Checkbox } from "@/components/ui/checkbox";
import { SecretField } from "@/components/secret-field";
import { useMe } from "@/components/session-gate";
import { LIST_SURFACE, SettingsSection } from "@/components/settings-section";

function messageOf(err: unknown): string {
  return err instanceof Error ? err.message : "Request failed";
}

interface AccountPickerProps {
  idPrefix: string;
  usernames: readonly string[];
  selected: readonly string[];
  onChange: (selected: string[]) => void;
}

/**
 * The Steam accounts a visitor may see: toggle chips, each a real checkbox inside
 * its label, so it keeps the checkbox role, its name and the keyboard.
 */
function AccountPicker({
  idPrefix,
  usernames,
  selected,
  onChange,
}: AccountPickerProps): React.JSX.Element {
  return (
    <fieldset className="space-y-2">
      <legend className="text-[13px] font-medium text-muted-foreground">
        Accounts they can see
      </legend>
      {usernames.length === 0 ? (
        <EmptyState>No Steam account linked yet.</EmptyState>
      ) : (
        <div className="flex max-h-40 flex-wrap gap-2 overflow-y-auto p-1">
          {usernames.map((username) => (
            <label
              key={username}
              className="inline-flex h-7 cursor-pointer items-center rounded-full border border-border px-3 text-[13px] text-muted-foreground transition-colors hover:text-foreground has-checked:border-foreground has-checked:bg-foreground has-checked:font-medium has-checked:text-background has-focus-visible:outline-2 has-focus-visible:outline-offset-2 has-focus-visible:outline-ring"
              htmlFor={`${idPrefix}-${username}`}
            >
              <Checkbox
                className="sr-only"
                id={`${idPrefix}-${username}`}
                checked={selected.includes(username)}
                onChange={(event) => {
                  onChange(
                    event.target.checked
                      ? [...selected, username]
                      : selected.filter((name) => name !== username),
                  );
                }}
              />
              {username}
            </label>
          ))}
        </div>
      )}
    </fieldset>
  );
}

function RoleSelect({
  id,
  value,
  disabled,
  onChange,
}: {
  id: string;
  value: Role;
  disabled?: boolean;
  onChange: (role: Role) => void;
}): React.JSX.Element {
  return (
    <Select
      id={id}
      value={value}
      disabled={disabled}
      onChange={(event) => {
        if (isRole(event.target.value)) onChange(event.target.value);
      }}
    >
      {[...ROLES].reverse().map((role) => (
        <option key={role} value={role}>
          {role}
        </option>
      ))}
    </Select>
  );
}

/** The one time a temporary password is visible: the backend keeps only its hash. */
function TemporaryPasswordDialog({
  result,
  onClose,
}: {
  result: TemporaryPassword;
  onClose: () => void;
}): React.JSX.Element {
  const invite = inviteMessage(
    window.location.origin,
    result.user.username,
    result.temporaryPassword,
  );
  return (
    <Dialog
      title={`Temporary password for ${result.user.username}`}
      description="Shown this once. They choose their own at the first sign-in."
      onClose={onClose}
    >
      <div className="divide-y divide-divider">
        <SecretField label="Temporary password" value={result.temporaryPassword} />
        <SecretField
          label="Invite message"
          value={invite}
          // One spare row: the address line can wrap in a narrow dialog.
          rows={invite.split("\n").length + 1}
          copyLabel="Copy invite"
        />
      </div>
    </Dialog>
  );
}

interface UserRowProps {
  user: User;
  users: readonly User[];
  usernames: readonly string[];
  isSelf: boolean;
  onChanged: (user: User) => void;
  onDeleted: (id: string) => void;
  onTemporary: (result: TemporaryPassword) => void;
}

function UserRow({
  user,
  users,
  usernames,
  isSelf,
  onChanged,
  onDeleted,
  onTemporary,
}: UserRowProps): React.JSX.Element {
  const [busy, setBusy] = useState(false);
  const now = new Date();
  const locked = isSelf || isLastAdmin(users, user);
  const lockReason = isSelf
    ? "Manage your own account from the user menu"
    : "The last admin stays an admin";

  async function run(action: () => Promise<void>): Promise<void> {
    setBusy(true);
    try {
      await action();
    } catch (err) {
      toast(`${user.username}: ${messageOf(err)}`);
    } finally {
      setBusy(false);
    }
  }

  function save(role: Role, accounts: readonly string[]): void {
    void run(async () => {
      onChanged(await updateUser(user.id, role, role === "Visitor" ? accounts : []));
      toast(`Saved ${user.username}.`);
    });
  }

  return (
    <li className="flex flex-col gap-3 px-3.5 py-3">
      <div className="flex flex-wrap items-center gap-x-3 gap-y-2">
        <div className="min-w-0 flex-1">
          <p className="truncate font-semibold">
            {user.username}
            {isSelf && <span className="font-normal text-muted-foreground"> · you</span>}
          </p>
          <p className="text-xs text-muted-foreground">
            {user.temporaryPasswordExpired ? (
              "Temporary password expired: reset it to issue a new one"
            ) : user.mustChangePassword ? (
              "Has not chosen a password yet"
            ) : (
              <>
                Added <RelativeTime iso={user.createdAt} now={now} />
              </>
            )}
            {" · "}
            {user.lastSignInAt === null ? (
              "Never signed in"
            ) : (
              <>
                Last sign-in <RelativeTime iso={user.lastSignInAt} now={now} />
              </>
            )}
          </p>
        </div>
        <label htmlFor={`role-${user.id}`} className="sr-only">
          Role of {user.username}
        </label>
        <RoleSelect
          id={`role-${user.id}`}
          value={user.role}
          disabled={busy || locked}
          onChange={(role) => {
            if (window.confirm(`Make ${user.username} ${role}? They are signed out everywhere.`)) {
              save(role, user.accounts);
            }
          }}
        />
        <Button
          size="sm"
          variant="outline"
          disabled={busy || isSelf}
          title={isSelf ? lockReason : undefined}
          onClick={() => {
            if (
              !window.confirm(
                `Reset the password of ${user.username}? They are signed out everywhere.`,
              )
            )
              return;
            void run(async () => {
              onTemporary(await resetUserPassword(user.id));
            });
          }}
        >
          <KeyRound aria-hidden /> Reset password
        </Button>
        <RemoveButton
          label={`Delete ${user.username}`}
          question={`Delete ${user.username}?`}
          consequence="They are signed out at once."
          action="Delete"
          disabled={busy || locked}
          hint={locked ? lockReason : undefined}
          onConfirm={() => {
            void run(async () => {
              await deleteUser(user.id);
              onDeleted(user.id);
              toast(`Deleted ${user.username}.`);
            });
          }}
        />
      </div>
      {user.role === "Visitor" && (
        <AccountPicker
          idPrefix={`accounts-${user.id}`}
          usernames={usernames}
          selected={user.accounts}
          onChange={(accounts) => {
            save("Visitor", accounts);
          }}
        />
      )}
    </li>
  );
}

function NewUserForm({
  usernames,
  onCreated,
}: {
  usernames: readonly string[];
  onCreated: (result: TemporaryPassword) => void;
}): React.JSX.Element {
  const [username, setUsername] = useState("");
  const [role, setRole] = useState<Role>("Visitor");
  const [accounts, setAccounts] = useState<string[]>([]);
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  async function handleSubmit(event: React.SubmitEvent<HTMLFormElement>): Promise<void> {
    event.preventDefault();
    const problem = usernameProblem(username);
    if (problem !== null) {
      setError(problem);
      return;
    }
    setBusy(true);
    setError(null);
    try {
      onCreated(await createUser(username, role, role === "Visitor" ? accounts : []));
      setUsername("");
      setAccounts([]);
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
      className="space-y-4"
    >
      <div className="flex flex-wrap items-end gap-3">
        <div className="flex max-w-[360px] min-w-48 flex-1 flex-col gap-2">
          <Label htmlFor="new-user-name">Username</Label>
          <Input
            id="new-user-name"
            autoComplete="off"
            spellCheck={false}
            value={username}
            onChange={(event) => {
              setUsername(event.target.value);
            }}
            required
          />
        </div>
        <div className="flex flex-col gap-2">
          <Label htmlFor="new-user-role">Role</Label>
          <RoleSelect id="new-user-role" value={role} onChange={setRole} />
        </div>
        <Button type="submit" variant="outline" pending={busy}>
          {!busy && <UserPlus aria-hidden />} Add user
        </Button>
      </div>
      <p className="text-[13px] text-muted-foreground">{ROLE_DESCRIPTIONS[role]}</p>
      {role === "Visitor" && (
        <AccountPicker
          idPrefix="new-user-accounts"
          usernames={usernames}
          selected={accounts}
          onChange={setAccounts}
        />
      )}
      {error && (
        <p role="alert" className="text-[13px] text-destructive">
          {error}
        </p>
      )}
    </form>
  );
}

/** Settings → Users, for admins: who signs in, with which role, and what a visitor sees. */
export function UsersPanel(): React.JSX.Element {
  const me = useMe();
  const [users, setUsers] = useState<User[] | null>(null);
  const [usernames, setUsernames] = useState<string[]>([]);
  const [loadError, setLoadError] = useState<string | null>(null);
  const [temporary, setTemporary] = useState<TemporaryPassword | null>(null);

  useEffect(() => {
    let cancelled = false;
    Promise.all([listUsers(), listAccounts()]).then(
      ([list, accounts]) => {
        if (cancelled) return;
        setUsers(list);
        setUsernames(accounts.map((account) => account.username));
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
    <SettingsSection
      title="Users"
      description={
        <>
          Who signs in to Presence.
          <InfoTip label="About roles">
            Admins do everything; operators run the accounts; visitors only see the accounts linked
            to them.
          </InfoTip>
        </>
      }
    >
      {loadError && <p className="text-[13px] text-destructive">{loadError}</p>}
      {users === null && !loadError && (
        <div aria-hidden className="h-12 rounded-md bg-secondary motion-safe:animate-pulse" />
      )}
      {users && (
        <ul className={cn(LIST_SURFACE, "divide-y divide-divider")}>
          {users.map((user) => (
            <UserRow
              key={user.id}
              user={user}
              users={users}
              usernames={usernames}
              isSelf={user.id === me?.id}
              onChanged={(changed) => {
                setUsers(
                  (current) =>
                    current?.map((other) => (other.id === changed.id ? changed : other)) ?? null,
                );
              }}
              onDeleted={(id) => {
                setUsers((current) => current?.filter((other) => other.id !== id) ?? null);
              }}
              onTemporary={(result) => {
                setUsers(
                  (current) =>
                    current?.map((other) => (other.id === result.user.id ? result.user : other)) ??
                    null,
                );
                setTemporary(result);
              }}
            />
          ))}
        </ul>
      )}
      {users && (
        <NewUserForm
          usernames={usernames}
          onCreated={(result) => {
            setUsers((current) => [...(current ?? []), result.user]);
            setTemporary(result);
            toast(`Added ${result.user.username}.`);
          }}
        />
      )}
      {temporary && (
        <TemporaryPasswordDialog
          result={temporary}
          onClose={() => {
            setTemporary(null);
          }}
        />
      )}
    </SettingsSection>
  );
}
