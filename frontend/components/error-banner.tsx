/** Page-level error strip; renders nothing when there is no message. */
export function ErrorBanner({ message }: { message: string | null }): React.JSX.Element | null {
  if (!message) {
    return null;
  }

  return (
    <p className="rounded-md border border-destructive/40 bg-destructive/10 px-4 py-2 text-sm text-destructive">
      {message}
    </p>
  );
}
