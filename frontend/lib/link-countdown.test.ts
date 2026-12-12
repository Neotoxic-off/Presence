import assert from "node:assert/strict";
import { describe, it } from "node:test";

import { linkCountdown, type LinkCountdown } from "./link-countdown.ts";

const EXPIRES_AT = "2026-12-12T10:03:00Z";
const DEADLINE = Date.parse(EXPIRES_AT);
/** Shown three minutes before the deadline, as the backend hands out codes. */
const SHOWN_AT = DEADLINE - 180_000;

describe("linkCountdown", () => {
  const cases: [string, number, LinkCountdown][] = [
    ["is full when just shown", SHOWN_AT, { secondsLeft: 180, fractionLeft: 1, label: "3:00" }],
    [
      "is half gone halfway",
      SHOWN_AT + 90_000,
      { secondsLeft: 90, fractionLeft: 0.5, label: "1:30" },
    ],
    [
      "rounds a part second up",
      DEADLINE - 59_001,
      { secondsLeft: 60, fractionLeft: 59_001 / 180_000, label: "1:00" },
    ],
    [
      "pads single seconds",
      DEADLINE - 5_000,
      { secondsLeft: 5, fractionLeft: 5 / 180, label: "0:05" },
    ],
    ["is empty at the deadline", DEADLINE, { secondsLeft: 0, fractionLeft: 0, label: "0:00" }],
    [
      "stays empty past the deadline",
      DEADLINE + 10_000,
      { secondsLeft: 0, fractionLeft: 0, label: "0:00" },
    ],
    [
      "never overflows when the clock reads before the code was shown",
      SHOWN_AT - 30_000,
      { secondsLeft: 210, fractionLeft: 1, label: "3:30" },
    ],
  ];

  for (const [name, now, expected] of cases) {
    it(name, () => {
      assert.deepEqual(linkCountdown(EXPIRES_AT, SHOWN_AT, now), expected);
    });
  }

  it("is empty when shown after the deadline (a clock ahead of the backend's)", () => {
    assert.deepEqual(linkCountdown(EXPIRES_AT, DEADLINE + 1_000, DEADLINE + 1_000), {
      secondsLeft: 0,
      fractionLeft: 0,
      label: "0:00",
    });
  });

  it("returns null for a date that does not parse", () => {
    assert.equal(linkCountdown("soon", SHOWN_AT, SHOWN_AT), null);
  });
});
