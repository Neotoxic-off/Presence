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

function NavLinks(): React.JSX.Element {
  const pathname = usePathname();

  return (
    <nav className="scroll-x flex items-center gap-1">
      {NAV.map((item) => {
        const active = item.href === "/" ? pathname === "/" : pathname.startsWith(item.href);

        return (
          <Link
            key={item.href}
            href={item.href}
            className={cn(
              "shrink-0 rounded-md px-2.5 py-1.5 text-xs uppercase tracking-[0.15em] transition-colors sm:px-3",
              active
                ? "bg-secondary text-foreground"
                : "text-muted-foreground hover:text-foreground",
            )}
          >
            {item.label}
          </Link>
        );
      })}
    </nav>
  );
}

export function SiteHeader(): React.JSX.Element {
  const router = useRouter();

  return (
    <header className="sticky top-0 z-10 border-b border-border/70 bg-background/85 backdrop-blur">
      <div className="mx-auto flex h-14 max-w-4xl items-center justify-between gap-2 px-4 sm:px-6">
        <div className="flex min-w-0 items-center gap-3 sm:gap-6">
          <Link href="/" className="flex shrink-0 items-center gap-2 sm:gap-3">
            <span className="glow-dot size-2 rounded-full bg-primary" aria-hidden />
            <span className="text-xs font-semibold uppercase tracking-[0.2em] sm:text-sm sm:tracking-[0.35em]">
              Presence
            </span>
          </Link>
          <NavLinks />
        </div>
        <Button
          size="icon"
          variant="ghost"
          className="shrink-0"
          aria-label="Sign out"
          title="Sign out"
          onClick={() => {
            void fetch("/auth/logout", { method: "POST" }).then(() => {
              router.replace("/login");
              router.refresh();
            });
          }}
        >
          <LogOut />
        </Button>
      </div>
    </header>
  );
}
