import assert from "node:assert/strict";
import { describe, it } from "node:test";

import { greeting, inGameHeadline } from "./greeting.ts";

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

describe("inGameHeadline", () => {
  const cases: [string, number, number, string][] = [
    ["no account at all", 0, 0, "No accounts yet."],
    ["accounts but none in-game", 0, 4, "No account is in-game."],
    ["one in-game is singular", 1, 4, "1 account is in-game."],
    ["several in-game is plural", 3, 6, "3 accounts are in-game."],
  ];

  for (const [name, inGame, total, expected] of cases) {
    it(name, () => {
      assert.equal(inGameHeadline(inGame, total), expected);
    });
  }
});
