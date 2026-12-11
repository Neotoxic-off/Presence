import { CircleX } from "lucide-react";

/** Page-level error strip; renders nothing when there is no message. */
export function ErrorBanner({ message }: { message: string | null }): React.JSX.Element | null {
  if (!message) {
    return null;
  }

  return (
    <p
      role="alert"
      className="flex items-start gap-2 rounded-lg border border-destructive/40 bg-card px-3.5 py-2.5 text-[13px] text-destructive"
    >
      <CircleX className="mt-px size-3.5 shrink-0" aria-hidden />
      {message}
    </p>
  );
}
