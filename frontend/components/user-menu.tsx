"use client";

import { useState } from "react";
import { useRouter } from "next/navigation";
import { KeyRound, LogOut, Smartphone } from "lucide-react";

import { toast } from "@/lib/toast";
import { Button } from "@/components/ui/button";
import { Dialog } from "@/components/ui/dialog";
import { Menu, MenuItem, MenuSeparator } from "@/components/ui/menu";
import { ChangePasswordForm } from "@/components/change-password-form";
import { PhoneNotifications } from "@/components/phone-notifications";
import { signOut, useMe } from "@/components/session-gate";

interface UserMenuProps {
  /** Header tabs a phone has no room for, listed first in the menu there. */
  readonly phonePages: readonly { href: string; label: string }[];
}

/** Who is signed in, with the own password change, phone notifications and the sign-out. */
export function UserMenu({ phonePages }: UserMenuProps): React.JSX.Element {
  const me = useMe();
  const router = useRouter();
  const [changing, setChanging] = useState(false);
  const [phone, setPhone] = useState(false);

  return (
    <>
      <Menu
        trigger={(props) => (
          <Button
            {...props}
            size="sm"
            variant="ghost"
            aria-label={me ? `Account: ${me.username}, ${me.role}` : "Account"}
            className="shrink-0 gap-2 pl-1 max-sm:size-11 max-sm:justify-center max-sm:p-0"
          >
            <span
              aria-hidden
              className="grid size-6 place-items-center rounded-full bg-secondary text-xs font-bold text-foreground uppercase"
            >
              {me?.username.charAt(0) ?? "·"}
            </span>
            <span className="hidden max-w-32 truncate sm:inline">{me?.username ?? "Account"}</span>
          </Button>
        )}
      >
        {me && (
          <>
            <div className="px-2 py-1.5">
              <p className="truncate text-[13px] font-semibold">{me.username}</p>
              <p className="text-xs text-muted-foreground">{me.role}</p>
            </div>
            <MenuSeparator />
          </>
        )}
        {phonePages.map((page) => (
          <MenuItem
            key={page.href}
            className="sm:hidden"
            onClick={() => {
              router.push(page.href);
            }}
          >
            {page.label}
          </MenuItem>
        ))}
        <MenuItem
          onClick={() => {
            setChanging(true);
          }}
        >
          <KeyRound aria-hidden /> Change password
        </MenuItem>
        <MenuItem
          onClick={() => {
            setPhone(true);
          }}
        >
          <Smartphone aria-hidden /> Phone notifications
        </MenuItem>
        <MenuItem onClick={() => void signOut()}>
          <LogOut aria-hidden /> Sign out
        </MenuItem>
      </Menu>
      {phone && (
        <Dialog
          title="Phone notifications"
          description="Push to this phone or browser, on top of Discord."
          onClose={() => {
            setPhone(false);
          }}
        >
          <PhoneNotifications />
        </Dialog>
      )}
      {changing && (
        <Dialog
          title="Change password"
          description="Your other sessions sign out; this one stays."
          onClose={() => {
            setChanging(false);
          }}
        >
          <div className="p-5">
            <ChangePasswordForm
              username={me?.username ?? ""}
              onChanged={() => {
                setChanging(false);
                toast("Password changed. Your other sessions are signed out.");
              }}
            />
          </div>
        </Dialog>
      )}
    </>
  );
}
