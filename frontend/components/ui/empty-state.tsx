import { cn } from "@/lib/utils";

interface EmptyStateProps {
  /** One line saying what is missing. */
  readonly children: React.ReactNode;
  /** The one thing to do about it, e.g. a button. */
  readonly action?: React.ReactNode;
  readonly className?: string;
}

/** The one empty state: a muted line of text and an optional action. */
export function EmptyState({ children, action, className }: EmptyStateProps): React.JSX.Element {
  return (
    <div
      className={cn(
        "flex flex-wrap items-center justify-between gap-3 text-[13px] text-muted-foreground",
        className,
      )}
    >
      <p>{children}</p>
      {action}
    </div>
  );
}
