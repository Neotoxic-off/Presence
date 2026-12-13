/**
 * Copies `text`, or answers false so the caller can fall back to a selected
 * field: `navigator.clipboard` is undefined outside a secure context (plain
 * HTTP on a LAN address), and its write can be refused.
 */
export async function copyText(text: string, clipboard: Clipboard | undefined): Promise<boolean> {
  if (clipboard === undefined) {
    return false;
  }
  try {
    await clipboard.writeText(text);
    return true;
  } catch {
    return false;
  }
}
