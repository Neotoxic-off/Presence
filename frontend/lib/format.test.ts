import assert from "node:assert/strict";
import { describe, it } from "node:test";

import { formatHours } from "./format.ts";

describe("formatHours", () => {
  const cases: [string, number, string][] = [
    ["zero is 0 min", 0, "0 min"],
    ["a negative value is 0 min", -5, "0 min"],
    ["NaN is 0 min", Number.NaN, "0 min"],
    ["under a minute rounds to minutes", 0.4, "0 min"],
    ["under an hour shows minutes", 59, "59 min"],
    ["minutes are rounded", 59.6, "60 min"],
    ["one hour switches to hours with a decimal", 60, "1.0 h"],
    ["an hour and a half keeps the decimal", 90, "1.5 h"],
    ["just under ten hours keeps the decimal", 599, "10.0 h"],
    ["ten hours drops the decimal", 600, "10 h"],
    ["many hours are rounded", 6_029, "100 h"],
  ];

  for (const [name, minutes, expected] of cases) {
    it(name, () => {
      assert.equal(formatHours(minutes), expected);
    });
  }
});
