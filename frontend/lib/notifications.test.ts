import assert from "node:assert/strict";
import { describe, it } from "node:test";

import { type AppNotification } from "./api.ts";
import { displayTitle, groupByDay, notificationHref, unreadBadge } from "./notifications.ts";

// Local times: the test runner pins TZ to America/Los_Angeles.
const NOW = new Date(2026, 11, 12, 9, 30);

function item(id: number, at: string): AppNotification {
  return {
    id,
    at,
    username: null,
    title: `n${id}`,
    detail: "",
    level: "info",
    section: "overview",
  };
}

describe("notificationHref", () => {
  const cases: [string, Pick<AppNotification, "username" | "section">, string | null][] = [
    [
      "opens the account on its tab",
      { username: "al ice", section: "health" },
      "/accounts/al%20ice?tab=health",
    ],
    ["opens the overview without a tab", { username: "bob", section: "overview" }, "/accounts/bob"],
    [
      "falls back to the overview on an unknown tab",
      { username: "bob", section: "nope" },
      "/accounts/bob",
    ],
    ["links nowhere for an app-wide item", { username: null, section: "health" }, null],
  ];

  for (const [name, notification, expected] of cases) {
    it(name, () => {
      assert.equal(notificationHref(notification), expected);
    });
  }
});

function local(day: number, hour: number): string {
  return new Date(2026, 11, day, hour).toISOString();
}

describe("groupByDay", () => {
  it("labels today, yesterday and older days, keeping the order", () => {
    const days = groupByDay(
      [
        item(5, local(12, 8)),
        item(4, local(12, 0)),
        item(3, local(11, 23)),
        item(2, local(8, 12)),
        item(1, local(1, 12)),
      ],
      NOW,
    );

    assert.deepEqual(
      days.map((day) => [day.label, day.items.map((entry) => entry.id)]),
      [
        ["Today", [5, 4]],
        ["Yesterday", [3]],
        ["Tue, Dec 8", [2]],
        ["Tue, Dec 1", [1]],
      ],
    );
  });

  it("uses the local day, not the UTC one", () => {
    // 23:00 in Los Angeles on Dec 11 is already Dec 12 in UTC.
    const [day] = groupByDay([item(1, local(11, 23))], NOW);

    assert.equal(day?.label, "Yesterday");
  });

  it("puts an unreadable date under Earlier", () => {
    const days = groupByDay([item(2, local(12, 8)), item(1, "not a date")], NOW);

    assert.deepEqual(
      days.map((day) => [day.key, day.label]),
      [
        ["2026-11-12", "Today"],
        ["earlier", "Earlier"],
      ],
    );
  });

  it("returns no day for no notification", () => {
    assert.deepEqual(groupByDay([], NOW), []);
  });
});

describe("unreadBadge", () => {
  const cases: [number, string | null][] = [
    [-1, null],
    [0, null],
    [1, "1"],
    [99, "99"],
    [100, "99+"],
  ];

  for (const [count, expected] of cases) {
    it(`shows ${String(expected)} for ${count}`, () => {
      assert.equal(unreadBadge(count), expected);
    });
  }
});

describe("displayTitle", () => {
  const cases: [string, string, string][] = [
    ["a leading emoji", "🎁 Free license added", "Free license added"],
    ["an emoji with a variation selector", "⚠️ Token expiring", "Token expiring"],
    ["a joined emoji sequence", "👩‍💻 New sign-in", "New sign-in"],
    ["a flag", "🇫🇷 Store region", "Store region"],
    ["no emoji", "Goal reached", "Goal reached"],
    ["a leading number", "3 cards dropped", "3 cards dropped"],
    ["an emoji later in the title", "Claimed 🎁", "Claimed 🎁"],
    ["only an emoji", "🎁", "🎁"],
  ];

  for (const [name, title, expected] of cases) {
    it(`strips ${name}`, () => {
      assert.equal(displayTitle(title), expected);
    });
  }
});
