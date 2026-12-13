import { cn } from "@/lib/utils";

interface ImageFallbackProps {
  /** The item type's icon (or an initial), centred. */
  readonly children: React.ReactNode;
  /** Size and radius of the image it stands in for. */
  readonly className?: string;
}

/** Stands in for a missing or failed image at the same size: the item type's icon on --secondary. */
export function ImageFallback({ children, className }: ImageFallbackProps): React.JSX.Element {
  return (
    <div
      aria-hidden
      className={cn(
        "flex shrink-0 items-center justify-center bg-secondary text-muted-foreground [&_svg]:size-5 [&_svg]:shrink-0",
        className,
      )}
    >
      {children}
    </div>
  );
}
