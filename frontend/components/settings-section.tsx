import { useId } from "react";

/** A list surface inside a flat section: the rows get one border, the section none. */
export const LIST_SURFACE = "overflow-hidden rounded-lg border border-border bg-card";

interface SettingsSectionProps {
  readonly title: string;
  /** One muted line under the heading, an InfoTip beside it if needed. */
  readonly description: React.ReactNode;
  /** A button aligned with the heading, e.g. "Add integration". */
  readonly action?: React.ReactNode;
  readonly children: React.ReactNode;
}

/** One flat block of Settings: a heading, its line, then the content without a card around it. */
export function SettingsSection({
  title,
  description,
  action,
  children,
}: SettingsSectionProps): React.JSX.Element {
  const id = useId();

  return (
    <section aria-labelledby={id} className="flex flex-col gap-4">
      <div className="flex flex-wrap items-end justify-between gap-3">
        <div className="flex min-w-0 flex-col gap-1">
          <h2 id={id} className="text-[17px] font-semibold">
            {title}
          </h2>
          <div className="flex items-center gap-2 text-[13px] text-muted-foreground">
            {description}
          </div>
        </div>
        {action}
      </div>
      {children}
    </section>
  );
}
