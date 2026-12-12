"use client";

import Link from "next/link";
import { usePathname, useRouter } from "next/navigation";
import { LogOut } from "lucide-react";

import { cn } from "@/lib/utils";
import { NotificationBell } from "@/components/notification-bell";
import { Button } from "@/components/ui/button";

const NAV = [
  { href: "/", label: "Home" },
  { href: "/manage", label: "Manage" },
  { href: "/settings", label: "Settings" },
];

/** Page width shared by the header and every page body. */
export const PAGE_CONTAINER = "mx-auto w-full max-w-[1320px] px-4 sm:px-8 lg:px-14";

/** The Presence mark: the favicon. */
export function LogoMark({ className }: { className?: string }): React.JSX.Element {
  return <span aria-hidden className={cn("brand-mark size-9 shrink-0", className)} />;
}

function isActive(href: string, pathname: string): boolean {
  if (href !== "/") {
    return pathname.startsWith(href);
  }
  // An account page is reached from the dashboard.
  return pathname === "/" || pathname.startsWith("/accounts");
}

function NavLinks(): React.JSX.Element {
  const pathname = usePathname();

  return (
    <nav aria-label="Main" className="scroll-x flex min-w-0 items-center gap-1.5 p-1">
      {NAV.map((item) => {
        const active = isActive(item.href, pathname);

        return (
          <Link
            key={item.href}
            href={item.href}
            aria-current={active ? "page" : undefined}
            className={cn(
              "shrink-0 rounded-full px-4 py-2 text-[15px] transition-colors duration-base ease-out-expo sm:px-[18px]",
              active
                ? "bg-foreground font-bold text-background"
                : "text-muted-foreground hover:bg-secondary hover:text-foreground",
            )}
          >
            {item.label}
          </Link>
        );
      })}
    </nav>
  );
}

interface SiteHeaderProps {
  /** Shown before Sign out on wide screens, e.g. "6 accounts" or the account's name. */
  crumb?: string | undefined;
}

export function SiteHeader({ crumb }: SiteHeaderProps): React.JSX.Element {
  const router = useRouter();

  return (
    <header className="sticky top-0 z-10">
      {/* The blur fades out at its bottom edge, so it never cuts a line through the glows. */}
      <div
        aria-hidden
        className="absolute inset-x-0 top-0 -bottom-6 -z-10 bg-background/70 [mask-image:linear-gradient(to_bottom,black_55%,transparent)] backdrop-blur-md"
      />
      <div className={cn(PAGE_CONTAINER, "flex h-[72px] items-center gap-3 sm:gap-5")}>
        <Link
          href="/"
          className="flex shrink-0 items-center gap-3 rounded-full text-xl font-bold"
          aria-label="Presence home"
        >
          <LogoMark />
          <span className="hidden xs:inline">Presence</span>
        </Link>
        <NavLinks />
        {crumb && (
          <span className="ml-auto hidden min-w-0 truncate text-muted-foreground md:block">
            {crumb}
          </span>
        )}
        <NotificationBell className={cn(!crumb && "ml-auto", "max-md:ml-auto")} />
        <Button
          size="sm"
          variant="ghost"
          aria-label="Sign out"
          className="shrink-0"
          onClick={() => {
            void fetch("/auth/logout", { method: "POST" }).then(() => {
              router.replace("/login");
              router.refresh();
            });
          }}
        >
          <LogOut aria-hidden /> <span className="hidden sm:inline">Sign out</span>
        </Button>
      </div>
    </header>
  );
}
