/**
 * The view-transition name shared by an account's tile on the dashboard and the
 * header of its page, so the tile morphs into the header. A name must be a CSS
 * identifier, so every UTF-16 unit a username may hold outside [A-Za-z0-9_-] is
 * written as its number.
 */
export function accountTransitionName(username: string): string {
  const safe = username.replace(/[^A-Za-z0-9_-]/g, (unit) => `_${String(unit.charCodeAt(0))}_`);
  return `account-${safe}`;
}
