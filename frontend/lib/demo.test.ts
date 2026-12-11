import assert from "node:assert/strict";
import { afterEach, beforeEach, describe, it, mock } from "node:test";

import { isAccountList } from "./api.ts";
import {
  DEMO_USERNAME,
  demoAccount,
  demoAchievements,
  demoEnabled,
  isDemoAccount,
} from "./demo.ts";

const STORAGE_KEY = "presence_demo";

describe("isDemoAccount", () => {
  const cases: [string, string, boolean][] = [
    ["recognises the demo username", DEMO_USERNAME, true],
    ["rejects another username", "alice", false],
    ["is case-sensitive", DEMO_USERNAME.toUpperCase(), false],
  ];

  for (const [name, username, expected] of cases) {
    it(name, () => {
      assert.equal(isDemoAccount(username), expected);
    });
  }
});

describe("demoEnabled", () => {
  it("is off outside the browser", () => {
    assert.equal(demoEnabled(), false);
  });

  describe("in the browser", () => {
    const stored = new Map<string, string>();

    function openPage(search: string, remembered: string | null): void {
      stored.clear();
      if (remembered !== null) {
        stored.set(STORAGE_KEY, remembered);
      }
      Object.defineProperty(globalThis, "window", {
        configurable: true,
        value: {
          location: { search },
          localStorage: {
            getItem: (key: string): string | null => stored.get(key) ?? null,
            setItem: (key: string, value: string): void => {
              stored.set(key, value);
            },
          },
        },
      });
    }

    afterEach(() => {
      Reflect.deleteProperty(globalThis, "window");
    });

    const cases: [string, string, string | null, boolean, string | undefined][] = [
      ["?demo=1 turns it on and remembers it", "?demo=1", null, true, "1"],
      ["?demo=0 turns it off and remembers it", "?demo=0", "1", false, "0"],
      ["no flag keeps the remembered choice", "", "1", true, "1"],
      ["no flag and nothing remembered is off", "", null, false, undefined],
      ["an unknown flag value is ignored", "?demo=yes", "1", true, "1"],
    ];

    for (const [name, search, remembered, enabled, rememberedAfter] of cases) {
      it(name, () => {
        openPage(search, remembered);

        assert.deepEqual([demoEnabled(), stored.get(STORAGE_KEY)], [enabled, rememberedAfter]);
      });
    }
  });
});

describe("demoAccount", () => {
  beforeEach(() => {
    mock.timers.enable({ apis: ["Date"], now: Date.UTC(2026, 0, 10, 12) });
  });

  afterEach(() => {
    mock.timers.reset();
  });

  it("passes the account list guard the stream applies", () => {
    assert.equal(isAccountList([demoAccount()]), true);
  });

  it("plots the 14 days up to today", () => {
    const dates = demoAccount().daily.map((day) => day.date);

    assert.deepEqual([dates.length, dates.at(0), dates.at(-1)], [14, "2025-12-28", "2026-01-10"]);
  });

  it("plays between 7.5 and 14.5 hours a day", () => {
    const minutes = demoAccount().daily.map((day) => day.minutes);

    assert.deepEqual(
      minutes.filter((value) => value < 450 || value > 870),
      [],
    );
  });

  it("pins the achievement its achievement list pins", () => {
    assert.equal(demoAccount().achievements?.pinned?.apiName, demoAchievements().pinnedAchievement);
  });

  it("counts the unlocked achievements of its list", () => {
    const list = demoAchievements().achievements;

    assert.deepEqual(
      demoAccount().achievements?.unlocked,
      list.filter((item) => item.unlocked).length,
    );
  });
});
