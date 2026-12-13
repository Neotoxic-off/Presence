import assert from "node:assert/strict";
import { describe, it } from "node:test";

import type { AccountStatus, CardDropGame, DailyPlaytime } from "./api.ts";
import { dropsLeft, goalPercent, isLive, tileFacts, todayMinutes } from "./account-summary.ts";

const NOW = new Date("2026-12-11T23:30:00Z");

describe("todayMinutes", () => {
  const cases: [string, DailyPlaytime[], number][] = [
    ["no history is 0", [], 0],
    [
      "today's entry is used",
      [
        { date: "2026-12-10", minutes: 50 },
        { date: "2026-12-11", minutes: 30 },
      ],
      30,
    ],
    ["a last entry from yesterday is not today", [{ date: "2026-12-10", minutes: 50 }], 0],
    [
      "today is found anywhere in the list",
      [
        { date: "2026-12-11", minutes: 7 },
        { date: "2026-12-09", minutes: 1 },
      ],
      7,
    ],
  ];

  for (const [name, daily, expected] of cases) {
    it(name, () => {
      assert.equal(todayMinutes({ daily }, NOW), expected);
    });
  }

  it("runs in a zone off UTC, so a local-date bug shows", () => {
    // Los Angeles in December: UTC-8 (set in test/resolve-aliases.ts).
    assert.equal(new Date("2026-12-11T12:00:00Z").getTimezoneOffset(), 480);
  });

  // Both days are present: a local-date bug picks the wrong one within 8 h after UTC midnight.
  const midnightCases: [string, string, number][] = [
    ["just before UTC midnight is still the 11th", "2026-12-11T23:50:00Z", 11],
    ["just after UTC midnight is already the 12th", "2026-12-12T00:10:00Z", 12],
  ];

  for (const [name, at, expected] of midnightCases) {
    it(name, () => {
      const daily = [
        { date: "2026-12-11", minutes: 11 },
        { date: "2026-12-12", minutes: 12 },
      ];

      assert.equal(todayMinutes({ daily }, new Date(at)), expected);
    });
  }
});

describe("goalPercent", () => {
  const cases: [string, number, number, number | null][] = [
    ["no goal is null", 0, 600, null],
    ["a negative goal is null", -1, 600, null],
    ["nothing emulated is 0", 10, 0, 0],
    ["half way", 10, 300, 50],
    ["exactly reached is 100", 10, 600, 100],
    ["past the goal stays at 100", 10, 900, 100],
  ];

  for (const [name, goalHours, emulatedMinutes, expected] of cases) {
    it(name, () => {
      assert.equal(goalPercent({ goalHours, emulatedMinutes }), expected);
    });
  }
});

describe("dropsLeft", () => {
  const cases: [string, CardDropGame[] | null, number | null][] = [
    ["badges not read yet is null", null, null],
    ["no game dropping is 0", [], 0],
    [
      "drops add up across games",
      [
        { appId: 1, dropsRemaining: 3 },
        { appId: 2, dropsRemaining: 4 },
      ],
      7,
    ],
  ];

  for (const [name, cardDrops, expected] of cases) {
    it(name, () => {
      assert.equal(dropsLeft({ cardDrops }), expected);
    });
  }
});

describe("isLive", () => {
  const cases: [AccountStatus, boolean][] = [
    ["Stopped", false],
    ["Connecting", false],
    ["Authenticating", false],
    ["InGame", true],
    ["Paused", true],
    ["PlayingElsewhere", true],
    ["InUseElsewhere", true],
    ["Error", false],
  ];

  for (const [status, expected] of cases) {
    it(`${status} is ${expected ? "live" : "not live"}`, () => {
      assert.equal(isLive(status), expected);
    });
  }
});

describe("tileFacts", () => {
  const achievements = { unlocked: 31, total: 49, pinned: null };
  const cases: [string, typeof achievements | null, number | undefined, string[]][] = [
    ["emulated hours alone", null, undefined, ["107 h emulated"]],
    ["then achievements", achievements, undefined, ["107 h emulated", "31 / 49 achievements"]],
    ["then players, without achievements", null, 3100, ["107 h emulated", "3.1 k playing"]],
    [
      "all three in order",
      achievements,
      0,
      ["107 h emulated", "31 / 49 achievements", "0 playing"],
    ],
  ];

  for (const [name, known, players, expected] of cases) {
    it(name, () => {
      assert.deepEqual(
        tileFacts({ emulatedMinutes: 6420, achievements: known }, players),
        expected,
      );
    });
  }
});
