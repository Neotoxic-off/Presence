"use client";

import { useRef } from "react";
import {
  Activity,
  ChartColumn,
  Gamepad2,
  Shield,
  Tag,
  TriangleAlert,
  Trophy,
  User,
  type LucideIcon,
} from "lucide-react";

import { ACCOUNT_SECTIONS, type AccountSection } from "@/lib/account-sections";
import { cn } from "@/lib/utils";
import { Badge } from "@/components/ui/badge";

interface SectionMeta {
  label: string;
  intro: string;
  icon: LucideIcon;
}

export const SECTION_META: Record<AccountSection, SectionMeta> = {
  overview: {
    label: "Overview",
    intro: "How much this account played and on what.",
    icon: ChartColumn,
  },
  games: {
    label: "Games",
    intro: "What is announced, how, and what the account owns.",
    icon: Gamepad2,
  },
  achievements: {
    label: "Achievements",
    intro: "Progress on the announced game.",
    icon: Trophy,
  },
  store: {
    label: "Store",
    intro: "Everything Presence claims, adds or watches on the store.",
    icon: Tag,
  },
  profile: { label: "Profile", intro: "What friends see of this account.", icon: User },
  security: {
    label: "Security",
    intro: "Steam Guard, devices, privacy and the link Presence runs on.",
    icon: Shield,
  },
  health: { label: "Health", intro: "Is the connection to Steam holding.", icon: Activity },
};

/** "2 to fix" in the alert style, on the Security group and its heading. */
export function FixBadge({ count }: { count: number }): React.JSX.Element | null {
  if (count === 0) return null;
  return (
    <Badge variant="destructive" className="shrink-0 gap-1 font-semibold">
      <TriangleAlert className="size-3" aria-hidden />
      {count} to fix
    </Badge>
  );
}

interface AccountSidebarProps {
  /** Prefix of the tab and panel ids, as `tabPanelProps` expects. */
  idPrefix: string;
  value: AccountSection;
  onChange: (value: AccountSection) => void;
  /** Short counter per group, e.g. "31/49". */
  hints: Partial<Record<AccountSection, string | undefined>>;
  /** Steam checks to fix, flagged on the Security group. */
  toFix: number;
}

const KEY_STEPS: Readonly<Record<string, number>> = {
  ArrowDown: 1,
  ArrowRight: 1,
  ArrowUp: -1,
  ArrowLeft: -1,
};

/**
 * The account page's groups as a vertical tab list: a sticky column beside the
 * content on a wide screen, a sideways-scrolling row above it on a narrow one.
 */
export function AccountSidebar({
  idPrefix,
  value,
  onChange,
  hints,
  toFix,
}: AccountSidebarProps): React.JSX.Element {
  const tabRefs = useRef(new Map<AccountSection, HTMLButtonElement>());

  function select(target: AccountSection | undefined): void {
    if (target === undefined) return;
    onChange(target);
    tabRefs.current.get(target)?.focus();
  }

  function onKeyDown(event: React.KeyboardEvent, index: number): void {
    const count = ACCOUNT_SECTIONS.length;
    const step = KEY_STEPS[event.key];
    if (step !== undefined) {
      select(ACCOUNT_SECTIONS[(index + step + count) % count]);
    } else if (event.key === "Home") {
      select(ACCOUNT_SECTIONS[0]);
    } else if (event.key === "End") {
      select(ACCOUNT_SECTIONS[count - 1]);
    } else {
      return;
    }
    event.preventDefault();
  }

  return (
    <div
      role="tablist"
      aria-label="Account sections"
      aria-orientation="vertical"
      className="scroll-x -mx-4 flex gap-1 px-4 py-1 max-[899px]:[mask-image:linear-gradient(to_right,transparent,#000_1rem,#000_calc(100%-1.5rem),transparent)] sm:-mx-8 sm:px-8 min-[900px]:sticky min-[900px]:top-24 min-[900px]:mx-0 min-[900px]:flex-col min-[900px]:overflow-visible min-[900px]:p-0"
    >
      {ACCOUNT_SECTIONS.map((section, index) => {
        const { label, icon: Icon } = SECTION_META[section];
        const active = section === value;
        const hint = hints[section];
        return (
          <button
            key={section}
            ref={(node) => {
              if (!node) return;
              tabRefs.current.set(section, node);
              return (): void => {
                tabRefs.current.delete(section);
              };
            }}
            id={`${idPrefix}-tab-${section}`}
            role="tab"
            type="button"
            aria-selected={active}
            aria-controls={`${idPrefix}-panel-${section}`}
            tabIndex={active ? 0 : -1}
            onClick={() => {
              onChange(section);
            }}
            onKeyDown={(event) => {
              onKeyDown(event, index);
            }}
            className={cn(
              "flex min-h-11 shrink-0 items-center gap-3 rounded-xl px-3.5 py-2.5 text-left text-[15px] transition-colors duration-base",
              active
                ? "bg-secondary font-semibold text-foreground shadow-[inset_0_-2px_0_var(--foreground)] min-[900px]:shadow-[inset_3px_0_0_var(--foreground)]"
                : "text-muted-foreground hover:bg-row-hover hover:text-foreground",
            )}
          >
            <Icon className="size-4 shrink-0" aria-hidden />
            {label}
            {section === "security" && toFix > 0 ? (
              <span className="ml-auto pl-2">
                <FixBadge count={toFix} />
              </span>
            ) : (
              hint && (
                <span className="ml-auto pl-2 text-[13px] font-normal text-muted-foreground tabular-nums">
                  {hint}
                </span>
              )
            )}
          </button>
        );
      })}
    </div>
  );
}
