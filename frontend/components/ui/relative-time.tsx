import { formatFullDate, formatRelativeTime } from "@/lib/format";

interface RelativeTimeProps {
  readonly iso: string;
  readonly now: Date;
}

/** "6 min ago", with the full local date and time on hover. */
export function RelativeTime({ iso, now }: RelativeTimeProps): React.JSX.Element {
  return (
    // The server renders another clock and locale than the browser: the text may differ by design.
    <time dateTime={iso} title={formatFullDate(iso)} suppressHydrationWarning>
      {formatRelativeTime(iso, now)}
    </time>
  );
}
