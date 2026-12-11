import assert from "node:assert/strict";
import { describe, it } from "node:test";

import { formatRichPresence, parseRichPresence } from "./rich-presence.ts";

describe("parseRichPresence", () => {
  const cases: [string, string, Record<string, string>][] = [
    ["empty text has no pair", "", {}],
    ["reads one pair", "steam_display=#Status", { steam_display: "#Status" }],
    ["reads one pair per line", "a=1\nb=2", { a: "1", b: "2" }],
    ["trims keys and values", "  a = 1  ", { a: "1" }],
    ["keeps later equal signs in the value", "a=b=c", { a: "b=c" }],
    ["skips a line without a key", "=x", {}],
    ["skips a line with a blank key", "  =x", {}],
    ["skips a line without an equal sign", "status", {}],
    ["skips a line without a value", "a=  ", {}],
    ["the last duplicate key wins", "a=1\na=2", { a: "2" }],
  ];

  for (const [name, raw, expected] of cases) {
    it(name, () => {
      assert.deepEqual(parseRichPresence(raw), expected);
    });
  }
});

describe("formatRichPresence", () => {
  const cases: [string, Record<string, string> | null, string][] = [
    ["no stored pairs is empty text", null, ""],
    ["an empty map is empty text", {}, ""],
    ["writes one key=value line per pair", { a: "1", b: "2" }, "a=1\nb=2"],
  ];

  for (const [name, pairs, expected] of cases) {
    it(name, () => {
      assert.equal(formatRichPresence(pairs), expected);
    });
  }

  it("round-trips through parseRichPresence", () => {
    const pairs = { steam_display: "#Status", status: "In a match" };

    assert.deepEqual(parseRichPresence(formatRichPresence(pairs)), pairs);
  });
});
