/** The account page's groups, in sidebar order. */
export const ACCOUNT_SECTIONS = [
  "overview",
  "games",
  "achievements",
  "store",
  "profile",
  "security",
  "health",
] as const;

export type AccountSection = (typeof ACCOUNT_SECTIONS)[number];

/** Tabs of the page before the sidebar, still found in bookmarks and links. */
const RENAMED = new Map<string, AccountSection>([
  ["session", "health"],
  ["steam", "profile"],
  ["account", "security"],
]);

function isAccountSection(value: string): value is AccountSection {
  return (ACCOUNT_SECTIONS as readonly string[]).includes(value);
}

/** The group a `?tab=` value opens; a missing or unknown value opens the overview. */
export function sectionFromQuery(value: string | null): AccountSection {
  if (value === null) return "overview";
  if (isAccountSection(value)) return value;
  return RENAMED.get(value) ?? "overview";
}
