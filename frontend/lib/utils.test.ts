import assert from "node:assert/strict";
import { describe, it } from "node:test";

import { cn } from "./utils.ts";

describe("cn", () => {
  const cases: [string, Parameters<typeof cn>, string][] = [
    ["joins class names", ["a", "b"], "a b"],
    ["drops falsy values", ["a", false, null, undefined, ""], "a"],
    ["flattens arrays and condition maps", [["a"], { b: true, c: false }], "a b"],
    ["lets the later Tailwind class win a conflict", ["p-2", "p-4"], "p-4"],
    ["returns an empty string without classes", [], ""],
  ];

  for (const [name, inputs, expected] of cases) {
    it(name, () => {
      assert.equal(cn(...inputs), expected);
    });
  }
});
