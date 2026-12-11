import assert from "node:assert/strict";
import { describe, it } from "node:test";

import {
  arrayOf,
  type Guard,
  isBoolean,
  isNumber,
  isRecord,
  isString,
  nullable,
  objectOf,
  oneOf,
  optional,
  recordOf,
} from "./json-guards.ts";

interface Sized {
  name: string;
  size?: number | undefined;
}

const isSized = objectOf<Sized>({ name: isString, size: optional(isNumber) });

describe("json guards", () => {
  const cases: [string, Guard<unknown>, unknown, boolean][] = [
    ["isRecord accepts a plain object", isRecord, { a: 1 }, true],
    ["isRecord rejects null", isRecord, null, false],
    ["isRecord rejects an array", isRecord, [], false],
    ["isString accepts the empty string", isString, "", true],
    ["isString rejects a number", isString, 1, false],
    ["isNumber accepts zero", isNumber, 0, true],
    ["isNumber rejects a numeric string", isNumber, "1", false],
    ["isBoolean accepts false", isBoolean, false, true],
    ["isBoolean rejects zero", isBoolean, 0, false],
    ["nullable accepts null", nullable(isString), null, true],
    ["nullable rejects undefined", nullable(isString), undefined, false],
    ["nullable still checks the inner type", nullable(isString), 1, false],
    ["optional accepts undefined", optional(isString), undefined, true],
    ["optional rejects null", optional(isString), null, false],
    ["arrayOf accepts an empty array", arrayOf(isNumber), [], true],
    ["arrayOf rejects a single bad item", arrayOf(isNumber), [1, "2"], false],
    ["arrayOf rejects an array-like object", arrayOf(isNumber), { 0: 1 }, false],
    ["recordOf accepts matching values", recordOf(isNumber), { "730": 2 }, true],
    ["recordOf rejects a single bad value", recordOf(isNumber), { a: 1, b: "x" }, false],
    ["recordOf rejects an array", recordOf(isNumber), [1], false],
    ["oneOf accepts a listed value", oneOf(["a", "b"]), "b", true],
    ["oneOf rejects an unlisted value", oneOf(["a", "b"]), "c", false],
    ["objectOf accepts valid properties", isSized, { name: "x", size: 1 }, true],
    ["objectOf accepts a missing optional property", isSized, { name: "x" }, true],
    ["objectOf ignores extra properties", isSized, { name: "x", extra: true }, true],
    ["objectOf rejects a missing required property", isSized, { size: 1 }, false],
    ["objectOf rejects a wrongly typed property", isSized, { name: "x", size: "1" }, false],
    ["objectOf rejects a non-object", isSized, "x", false],
  ];

  for (const [name, guard, value, expected] of cases) {
    it(name, () => {
      assert.equal(guard(value), expected);
    });
  }
});
