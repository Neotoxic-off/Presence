"use client";

import { useEffect, useState } from "react";
import Image from "next/image";
import Link from "next/link";
import { usePathname } from "next/navigation";

import { listAccounts } from "@/lib/api";
import { can, canOpen } from "@/lib/users";
import { cn } from "@/lib/utils";
import { NotificationBell } from "@/components/notification-bell";
import { useMe } from "@/components/session-gate";
import { UserMenu } from "@/components/user-menu";

const NAV = [
  { href: "/", label: "Home" },
  { href: "/manage", label: "Accounts" },
  { href: "/settings", label: "Settings" },
  { href: "/admin", label: "Fleet" },
];

/** Page width shared by the header and every page body. */
export const PAGE_CONTAINER = "mx-auto w-full max-w-[1320px] px-4 sm:px-8 lg:px-14";

/** The Presence mark: the round app icon. */
export function LogoMark({ className }: { className?: string }): React.JSX.Element {
  return (
    // Already sized for the screen: the PWA icon, served as is.
    <Image
      unoptimized
      src="/icon-192.png"
      alt=""
      width={192}
      height={192}
      className={cn("size-9 shrink-0", className)}
    />
  );
}

function isActive(href: string, pathname: string): boolean {
  if (href === "/") {
    return pathname === "/";
  }
  // An account page belongs to the Accounts tab.
  return pathname.startsWith(href) || (href === "/manage" && pathname.startsWith("/accounts"));
}

/** The tabs this role may open. */
function useNav(): typeof NAV {
  const role = useMe()?.role;
  // Until the role is known every tab shows, except Fleet, which only an Admin ever sees:
  // the backend refuses what the role cannot do.
  return NAV.filter((item) =>
    role === undefined ? item.href !== "/admin" : canOpen(role, item.href),
  );
}

/** Tabs a phone keeps in the header; the rest move into the user menu so the header stays on one line. */
const PHONE_TABS = 2;

function NavLinks({
  items,
  accountCount,
}: {
  items: typeof NAV;
  accountCount: number | undefined;
}): React.JSX.Element {
  const pathname = usePathname();

  return (
    <nav aria-label="Main" className="scroll-x flex min-w-0 items-center gap-1.5 p-1">
      {items.map((item, index) => {
        const active = isActive(item.href, pathname);
        const label =
          item.href === "/manage" && accountCount !== undefined
            ? `${item.label} (${String(accountCount)})`
            : item.label;

        return (
          <Link
            key={item.href}
            href={item.href}
            aria-current={active ? "page" : undefined}
            data-label={label}
            className={cn(
              // 44 px tall on a phone, the smallest comfortable touch target.
              index >= PHONE_TABS && "max-sm:hidden",
              // The hidden bold copy holds the bold width, so the active tab never shifts the others.
              "inline-flex min-h-11 shrink-0 flex-col items-center justify-center rounded-full px-3 py-2 text-[15px] transition-colors duration-base ease-out-expo after:invisible after:h-0 after:overflow-hidden after:font-bold after:content-[attr(data-label)] sm:min-h-0 sm:px-[18px]",
              active
                ? "bg-foreground font-bold text-background"
                : "text-muted-foreground hover:bg-secondary hover:text-foreground",
            )}
          >
            {label}
          </Link>
        );
      })}
    </nav>
  );
}

interface SiteHeaderProps {
  /** Shown before the bell on wide screens, e.g. the account's name. */
  crumb?: string | undefined;
  /**
   * Shown in the Accounts tab. null: the page is loading its own list and will pass it.
   * Left out: the page has no list, so the header asks for it once.
   */
  accountCount?: number | null | undefined;
}

// Each page mounts its own header: the last count keeps the Accounts tab its width while the next page loads.
let lastAccountCount: number | undefined;

/** The page's own count, else one fetch of the list; the last known count until then, undefined if none. */
function useAccountCount(known: number | null | undefined): number | undefined {
  const [fetched, setFetched] = useState<number | undefined>(lastAccountCount);

  useEffect(() => {
    if (typeof known === "number") {
      lastAccountCount = known;
      return;
    }
    if (known !== undefined) return;
    let cancelled = false;
    listAccounts().then(
      (accounts) => {
        lastAccountCount = accounts.length;
        if (!cancelled) setFetched(accounts.length);
      },
      () => {
        // The tab just shows "Accounts" without a count.
      },
    );
    return (): void => {
      cancelled = true;
    };
  }, [known]);

  return known ?? (known === null ? lastAccountCount : fetched);
}

export function SiteHeader({ crumb, accountCount }: SiteHeaderProps): React.JSX.Element {
  // A visitor has no Accounts tab, and the full account list is not theirs to read.
  const me = useMe();
  const fleet = me === null || can(me.role, "viewFleet");
  const count = useAccountCount(fleet ? accountCount : null);
  const nav = useNav();

  return (
    <header className="sticky top-0 z-10">
      {/* The blur fades out at its bottom edge, so it never cuts a line through the glows. */}
      <div
        aria-hidden
        className="absolute inset-x-0 top-0 -bottom-6 -z-10 bg-background/70 [mask-image:linear-gradient(to_bottom,black_55%,transparent)] backdrop-blur-md"
      />
      <div className={cn(PAGE_CONTAINER, "flex h-[72px] items-center gap-2 sm:gap-5")}>
        <Link
          href="/"
          className="flex min-h-11 min-w-11 shrink-0 items-center justify-center gap-3 rounded-full text-xl font-bold"
          aria-label="Presence home"
        >
          <LogoMark />
          <span className="hidden xs:inline">Presence</span>
        </Link>
        <NavLinks items={nav} accountCount={count} />
        {crumb && (
          <span className="ml-auto hidden min-w-0 truncate text-muted-foreground md:block">
            {crumb}
          </span>
        )}
        <NotificationBell
          className={cn(!crumb && "ml-auto", "max-md:ml-auto max-sm:[&>button]:size-11")}
        />
        <UserMenu phonePages={nav.slice(PHONE_TABS)} />
      </div>
    </header>
  );
}
