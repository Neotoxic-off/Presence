"use client";

import { useState } from "react";

import { type Account } from "@/lib/api";
import { useAccountsStream } from "@/lib/use-accounts-stream";
import { SiteHeader } from "@/components/site-header";
import { AccountForm } from "@/components/account-form";
import { AccountsTable } from "@/components/accounts-table";

export default function ManagePage() {
  const { accounts, error, setError } = useAccountsStream();
  const [editing, setEditing] = useState<Account | null>(null);

  return (
    <div className="min-h-dvh">
      <SiteHeader />

      <main className="mx-auto max-w-4xl space-y-6 px-6 py-10">
        {error && (
          <p className="rounded-md border border-destructive/40 bg-destructive/10 px-4 py-2 text-sm text-destructive">
            {error}
          </p>
        )}

        <AccountForm
          editing={editing}
          onSaved={() => setEditing(null)}
          onCancelEdit={() => setEditing(null)}
        />

        <AccountsTable accounts={accounts} onEdit={setEditing} onError={setError} />
      </main>
    </div>
  );
}
