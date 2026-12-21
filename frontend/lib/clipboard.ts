/**
 * Copies `text`, or falls back to `copySelection`: `navigator.clipboard` is
 * undefined outside a secure context (plain HTTP on a LAN address), and its
 * write can be refused. Without a clipboard the fallback runs before any
 * await, so it keeps the click's user activation.
 */
export async function copyText(
  text: string,
  clipboard: Clipboard | undefined,
  copySelection: () => boolean,
): Promise<boolean> {
  if (clipboard === undefined) {
    return copySelection();
  }
  try {
    await clipboard.writeText(text);
    return true;
  } catch {
    return copySelection();
  }
}
