import assert from "node:assert/strict";
import { describe, it } from "node:test";

import { greeting } from "./greeting.ts";

describe("greeting", () => {
  const cases: [string, number, string][] = [
    ["midnight is evening", 0, "Good evening."],
    ["just before five is evening", 4, "Good evening."],
    ["five is morning", 5, "Good morning."],
    ["just before noon is morning", 11, "Good morning."],
    ["noon is afternoon", 12, "Good afternoon."],
    ["just before six pm is afternoon", 17, "Good afternoon."],
    ["six pm is evening", 18, "Good evening."],
    ["late night is evening", 23, "Good evening."],
  ];

  for (const [name, hour, expected] of cases) {
    it(name, () => {
      assert.equal(greeting(new Date(2026, 11, 12, hour, 30)), expected);
    });
  }
});
