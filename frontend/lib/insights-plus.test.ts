import assert from "node:assert/strict";
import { afterEach, beforeEach, describe, it, mock } from "node:test";

import { ApiError } from "./api.ts";
import * as plus from "./insights-plus.ts";

const sent: string[] = [];

/** Answers each fetch with the next response. */
function backendReplies(...responses: Response[]): void {
  mock.method(globalThis, "fetch", (input: string | URL | Request): Promise<Response> => {
    sent.push(input instanceof Request ? input.url : input.toString());
    const response = responses.shift();
    return response ? Promise.resolve(response) : Promise.reject(new TypeError("fetch failed"));
  });
}

beforeEach(() => {
  sent.length = 0;
});

afterEach(() => {
  mock.restoreAll();
});

const NOW = Date.parse("2026-12-13T12:00:00Z");

const WISHLIST: plus.WishlistReport = {
  wishlistCount: 42,
  onSale: [
    {
      appId: 10,
      name: "Free game",
      discountPercent: 100,
      finalPrice: "0,00€",
      originalPrice: "19,99€",
      isFree: true,
    },
    {
      appId: 20,
      name: "Cheap game",
      discountPercent: 75,
      finalPrice: null,
      originalPrice: null,
      isFree: false,
    },
  ],
  readAt: "2026-12-13T11:00:00Z",
};

const GAMES: plus.PlayedGame[] = [
  {
    appId: 1,
    name: "Old",
    minutesTotal: 900,
    minutesTwoWeeks: 0,
    lastPlayed: "2026-01-01T00:00:00Z",
  },
  { appId: 2, name: "Never", minutesTotal: 50, minutesTwoWeeks: 0, lastPlayed: null },
  {
    appId: 3,
    name: "New",
    minutesTotal: 100,
    minutesTwoWeeks: 60,
    lastPlayed: "2026-12-12T00:00:00Z",
  },
];

const PLAYTIME: plus.PlaytimeReport = {
  games: GAMES,
  ownedCount: 120,
  readAt: "2026-12-13T11:00:00Z",
};

const HEALTH: plus.AccountHealthReport = {
  status: "InGame",
  uptimePercent: 98.25,
  reconnects: 2,
  disconnects: 3,
  sessionConflicts: 1,
  lastError: null,
  tokenState: "ok",
  tokenExpiresAt: 1_800_000_000,
  lastClaimAt: "2026-12-12T08:00:00Z",
  lastInsightReadAt: null,
  windowStart: "2026-12-06T12:00:00Z",
  segments: [{ state: "Connected", from: "2026-12-06T12:00:00Z", to: "2026-12-13T12:00:00Z" }],
};

const NEWS: plus.AppNews = {
  appId: 730,
  fetchedAt: "2026-12-13T10:00:00Z",
  items: [
    {
      gid: "9",
      title: "Patch",
      url: "https://store.steampowered.com/news/9",
      date: "2026-12-12T10:00:00Z",
      summary: "notes",
    },
  ],
};

describe("insight reads", () => {
  for (const [name, read, path, body] of [
    ["wishlist", plus.getWishlist, "/api/accounts/a%20b/wishlist", WISHLIST],
    ["playtime", plus.getPlaytime, "/api/accounts/a%20b/playtime", PLAYTIME],
    ["health", plus.getHealth, "/api/accounts/a%20b/health", HEALTH],
  ] as const) {
    it(`reads the ${name} of the account`, async () => {
      backendReplies(Response.json(body));

      assert.deepEqual(await read("a b"), body);
      assert.deepEqual(sent, [path]);
    });
  }

  it("rejects a health report with an unknown connection state", async () => {
    backendReplies(
      Response.json({ ...HEALTH, segments: [{ state: "Sleeping", from: "a", to: "b" }] }),
    );

    await assert.rejects(plus.getHealth("a"));
  });
});

describe("news reads", () => {
  it("reads the headlines", async () => {
    const headlines: plus.NewsHeadline[] = [
      { appId: 730, gid: "9", title: "Patch", date: "2026-12-12T10:00:00Z" },
    ];
    backendReplies(Response.json(headlines));

    assert.deepEqual(await plus.getNewsHeadlines(), headlines);
    assert.deepEqual(sent, ["/api/news"]);
  });

  it("reads the patch notes of one game", async () => {
    backendReplies(Response.json(NEWS));

    assert.deepEqual(await plus.getNews("730"), NEWS);
    assert.deepEqual(sent, ["/api/news/730"]);
  });

  it("reports a game with no news read yet as an ApiError with the backend message", async () => {
    backendReplies(Response.json({ error: "no news read for this game yet" }, { status: 404 }));

    await assert.rejects(plus.getNews("1"), (error: unknown) => {
      assert.ok(error instanceof ApiError);
      assert.equal(error.status, 404);
      return true;
    });
  });
});

describe("updatedAppIds", () => {
  it("keeps only the games patched within the last week", () => {
    const headlines: plus.NewsHeadline[] = [
      { appId: 1, gid: "a", title: "", date: "2026-12-12T12:00:00Z" },
      { appId: 2, gid: "b", title: "", date: "2026-12-06T12:00:00Z" },
      { appId: 3, gid: "c", title: "", date: "2026-11-01T00:00:00Z" },
      { appId: 4, gid: "d", title: "", date: "not a date" },
    ];

    assert.deepEqual([...plus.updatedAppIds(headlines, NOW)], [1]);
  });
});

describe("safeNewsUrl", () => {
  for (const [url, expected] of [
    ["https://store.steampowered.com/news/1", "https://store.steampowered.com/news/1"],
    ["http://example.com", null],
    ["javascript:alert(1)", null],
    [null, null],
  ] as const) {
    it(`maps ${String(url)} to ${String(expected)}`, () => {
      assert.equal(plus.safeNewsUrl(url), expected);
    });
  }
});

describe("sortGames", () => {
  it("puts the most recently played first, never-played last", () => {
    assert.deepEqual(
      plus.sortGames(GAMES, "recent").map((game) => game.appId),
      [3, 1, 2],
    );
  });

  it("puts the most hours first", () => {
    assert.deepEqual(
      plus.sortGames(GAMES, "total").map((game) => game.appId),
      [1, 3, 2],
    );
  });

  it("leaves the input as is", () => {
    plus.sortGames(GAMES, "total");

    assert.deepEqual(
      GAMES.map((game) => game.appId),
      [1, 2, 3],
    );
  });
});

describe("labels", () => {
  it("says Free at 100 % off and the percent otherwise", () => {
    assert.deepEqual(WISHLIST.onSale.map(plus.discountLabel), ["Free", "-75 %"]);
  });

  for (const [percent, expected] of [
    [null, "—"],
    [100, "100.0 %"],
    [98.25, "98.3 %"],
  ] as const) {
    it(`formats an uptime of ${String(percent)} as ${expected}`, () => {
      assert.equal(plus.formatUptime(percent), expected);
    });
  }
});

describe("timelineBars", () => {
  const start = "2026-12-06T12:00:00Z";

  it("places each segment in percent of the window", () => {
    const bars = plus.timelineBars(
      [
        { state: "Disconnected", from: "2026-12-05T00:00:00Z", to: "2026-12-07T12:00:00Z" },
        { state: "Connected", from: "2026-12-07T12:00:00Z", to: "2026-12-13T12:00:00Z" },
      ],
      start,
      NOW,
    );

    const rounded = (value: number): number => Math.round(value * 100) / 100;
    assert.deepEqual(
      bars.map((bar) => [bar.state, rounded(bar.left), rounded(bar.width)]),
      [
        ["Disconnected", 0, 14.29],
        ["Connected", 14.29, 85.71],
      ],
    );
  });

  for (const windowStart of ["not a date", "2026-12-13T12:00:00Z"]) {
    it(`draws nothing for an empty or unreadable window (${windowStart})`, () => {
      assert.deepEqual(plus.timelineBars(HEALTH.segments, windowStart, NOW), []);
    });
  }
});
