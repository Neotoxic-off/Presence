// Runtime checks that narrow untyped JSON to the types the UI relies on.

export type Guard<T> = (value: unknown) => value is T;

/** One guard per property, optional ones included, so a missing check fails to compile. */
export type Shape<T> = { readonly [K in keyof T]-?: Guard<T[K]> };

export function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === "object" && value !== null && !Array.isArray(value);
}

export function isString(value: unknown): value is string {
  return typeof value === "string";
}

export function isNumber(value: unknown): value is number {
  return typeof value === "number";
}

export function isBoolean(value: unknown): value is boolean {
  return typeof value === "boolean";
}

export function nullable<T>(guard: Guard<T>): Guard<T | null> {
  return (value): value is T | null => value === null || guard(value);
}

export function optional<T>(guard: Guard<T>): Guard<T | undefined> {
  return (value): value is T | undefined => value === undefined || guard(value);
}

export function arrayOf<T>(guard: Guard<T>): Guard<T[]> {
  return (value): value is T[] => Array.isArray(value) && value.every(guard);
}

export function recordOf<T>(guard: Guard<T>): Guard<Record<string, T>> {
  return (value): value is Record<string, T> =>
    isRecord(value) && Object.values(value).every(guard);
}

export function oneOf<const T extends readonly string[]>(options: T): Guard<T[number]> {
  return (value): value is T[number] => options.some((option) => option === value);
}

export function objectOf<T>(shape: Shape<T>): Guard<T> {
  return (value): value is T => {
    if (!isRecord(value)) {
      return false;
    }
    for (const key in shape) {
      if (!shape[key](value[key])) {
        return false;
      }
    }
    return true;
  };
}
