/** Parses the form's `key=value` lines; lines without a key or a value are skipped. */
export function parseRichPresence(raw: string): Record<string, string> {
  const pairs: Record<string, string> = {};
  for (const line of raw.split("\n")) {
    const index = line.indexOf("=");
    if (index <= 0) continue;
    const key = line.slice(0, index).trim();
    const value = line.slice(index + 1).trim();
    if (key && value) pairs[key] = value;
  }
  return pairs;
}

/** The stored pairs as the form's `key=value` lines. */
export function formatRichPresence(pairs: Record<string, string> | null): string {
  return Object.entries(pairs ?? {})
    .map(([key, value]) => `${key}=${value}`)
    .join("\n");
}
