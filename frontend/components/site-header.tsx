"use client";

import Link from "next/link";
import { usePathname, useRouter } from "next/navigation";
import { LogOut } from "lucide-react";

import { cn } from "@/lib/utils";
import { Button } from "@/components/ui/button";

const NAV = [
  { href: "/", label: "Dashboard" },
  { href: "/manage", label: "Manage" },
];

/** Page width shared by the header and every page body. */
export const PAGE_CONTAINER = "mx-auto w-full max-w-[1200px] px-4 sm:px-6";

/** The Presence mark: a quiet ring around the live dot. */
export function LogoMark({ className }: { className?: string }): React.JSX.Element {
  return (
    <svg viewBox="0 0 24 24" aria-hidden className={cn("size-5 shrink-0", className)}>
      <circle cx="12" cy="12" r="10" fill="var(--border)" />
      <circle cx="12" cy="12" r="4" fill="var(--live-dot)" />
    </svg>
  );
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
    <nav aria-label="Main" className="scroll-x flex items-center gap-5">
      {NAV.map((item) => {
        const active = isActive(item.href, pathname);

        return (
          <Link
            key={item.href}
            href={item.href}
            aria-current={active ? "page" : undefined}
            className={cn(
              "-mb-px shrink-0 border-b-2 py-2.5 text-sm transition-colors",
              active
                ? "border-foreground font-medium text-foreground"
                : "border-transparent text-muted-foreground hover:text-foreground",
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
  /** Shown after the brand, e.g. "6 accounts" or the account's name. */
  crumb?: string | undefined;
}

export function SiteHeader({ crumb }: SiteHeaderProps): React.JSX.Element {
  const router = useRouter();

  return (
    <header className="sticky top-0 z-10 border-b border-border bg-background">
      <div className={PAGE_CONTAINER}>
        <div className="flex h-14 items-center gap-3">
          <Link href="/" className="flex shrink-0 items-center gap-2.5 font-semibold">
            <LogoMark />
            Presence
          </Link>
          {crumb && (
            <>
              <span className="text-muted-foreground" aria-hidden>
                /
              </span>
              <span className="min-w-0 truncate text-muted-foreground">{crumb}</span>
            </>
          )}
          <Button
            size="sm"
            variant="outline"
            className="ml-auto shrink-0"
            onClick={() => {
              void fetch("/auth/logout", { method: "POST" }).then(() => {
                router.replace("/login");
                router.refresh();
              });
            }}
          >
            <LogOut aria-hidden /> Sign out
          </Button>
        </div>
        <NavLinks />
      </div>
    </header>
  );
}
