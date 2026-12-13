import assert from "node:assert/strict";
import { afterEach, beforeEach, describe, it, mock } from "node:test";

import { ApiError } from "./api.ts";
import * as progress from "./steam-progress.ts";

const sent: [string, string, string | null][] = [];

/** Answers each fetch with the next response; a fetch past the last one fails like a dead network. */
function backendReplies(...responses: Response[]): void {
  mock.method(
    globalThis,
    "fetch",
    (input: string | URL | Request, init?: RequestInit): Promise<Response> => {
      const body = typeof init?.body === "string" ? init.body : null;
      sent.push([
        init?.method ?? "GET",
        input instanceof Request ? input.url : input.toString(),
        body,
      ]);
      const response = responses.shift();
      return response ? Promise.resolve(response) : Promise.reject(new TypeError("fetch failed"));
    },
  );
}

beforeEach(() => {
  sent.length = 0;
});

afterEach(() => {
  mock.restoreAll();
});

const REPORT: progress.ProgressReport = {
  level: 12,
  xp: 1_500,
  levelXp: 1_400,
  nextLevelXp: 1_600,
  xpToNextLevel: 100,
  communityBadge: { completed: 9, total: 28 },
  cardSets: {
    complete: 1,
    partial: 3,
    closest: [
      { appId: 440, name: "Orbit Garden", collected: 8, total: 8, complete: true, badgeLevel: 2 },
      { appId: 570, name: "Lantern Keep", collected: 3, total: 8, complete: false, badgeLevel: 0 },
    ],
  },
};

const PRIVACY: progress.PrivacyReport = {
  profile: "public",
  inventory: "private",
  gameDetails: "friendsOnly",
  friends: "public",
  warnings: [{ setting: "inventory", feature: "Public inventory", message: "Not public." }],
  settingsUrl: "https://steamcommunity.com/my/edit/settings",
};

const RUN: progress.DiscoveryRun = {
  at: "2026-12-12T10:00:00+00:00",
  queues: 3,
  skipped: 36,
  message: "Discovery queue: 3 queue(s) cleared, 36 game(s) seen",
};

describe("steam progress reads", () => {
  it("reads the level report of the account", async () => {
    backendReplies(Response.json(REPORT));

    assert.deepEqual(await progress.getProgress("a b"), REPORT);
    assert.deepEqual(sent, [["GET", "/api/accounts/a%20b/progress", null]]);
  });

  it("reads a report without xp nor card sets", async () => {
    const bare = { ...REPORT, xp: null, xpToNextLevel: null, communityBadge: null, cardSets: null };
    backendReplies(Response.json(bare));

    assert.deepEqual(await progress.getProgress("alice"), bare);
  });

  it("reads a card set whose counts are unknown", async () => {
    const closest = [
      {
        appId: 440,
        name: "Orbit Garden",
        collected: null,
        total: null,
        complete: false,
        badgeLevel: 0,
      },
    ];
    const unknownCounts = { ...REPORT, cardSets: { complete: 0, partial: 1, closest } };
    backendReplies(Response.json(unknownCounts));

    assert.deepEqual(await progress.getProgress("alice"), unknownCounts);
  });

  it("reads the privacy report", async () => {
    backendReplies(Response.json(PRIVACY));

    assert.deepEqual(await progress.getPrivacy("alice"), PRIVACY);
  });

  it("rejects a privacy link that is not https", async () => {
    backendReplies(Response.json({ ...PRIVACY, settingsUrl: "javascript:alert(1)" }));

    await assert.rejects(progress.getPrivacy("alice"), /Unexpected response shape/);
  });

  it("rejects an unknown privacy state", async () => {
    backendReplies(Response.json({ ...PRIVACY, profile: "hidden" }));

    await assert.rejects(progress.getPrivacy("alice"), /Unexpected response shape/);
  });

  it("surfaces a stopped account as an ApiError with its status", async () => {
    backendReplies(Response.json({ error: "alice is not running" }, { status: 409 }));

    await assert.rejects(
      progress.getProgress("alice"),
      (error: unknown) => error instanceof ApiError && error.status === 409,
    );
  });
});

describe("discovery queue", () => {
  it("reads the state with and without a last run", async () => {
    backendReplies(
      Response.json({ enabled: false, lastRun: null }),
      Response.json({ enabled: true, lastRun: RUN }),
    );

    assert.deepEqual(await progress.getDiscoveryState("alice"), { enabled: false, lastRun: null });
    assert.deepEqual(await progress.getDiscoveryState("alice"), { enabled: true, lastRun: RUN });
  });

  it("sends the opt-in as JSON", async () => {
    backendReplies(Response.json({ enabled: true, lastRun: null }));

    await progress.setDiscoveryEnabled("alice", true);

    assert.deepEqual(sent, [["PUT", "/api/accounts/alice/discovery-queue", '{"enabled":true}']]);
  });

  it("clears the queue and returns what it did", async () => {
    backendReplies(Response.json(RUN));

    assert.deepEqual(await progress.clearDiscoveryQueue("alice"), RUN);
    assert.deepEqual(sent, [["POST", "/api/accounts/alice/discovery-queue/clear", null]]);
  });
});

describe("player counts", () => {
  it("asks once per distinct game, at most one batch", async () => {
    backendReplies(Response.json({ counts: { "730": 812_000, "570": 640 } }));
    const ids = [730, 730, ...Array.from({ length: 30 }, (_, index) => index + 1)];

    const counts = await progress.getPlayerCounts(ids);

    assert.equal(counts.get(730), 812_000);
    assert.equal(counts.get(570), 640);
    assert.equal(counts.size, 2);
    const url = new URL(sent[0]?.[1] ?? "", "http://x");
    assert.equal(
      url.searchParams.get("appids")?.split(",").length,
      progress.MAX_PLAYER_COUNT_BATCH,
    );
  });

  it("asks nothing for no game", async () => {
    backendReplies();

    assert.equal((await progress.getPlayerCounts([])).size, 0);
    assert.equal(sent.length, 0);
  });

  it("rejects counts that are not numbers", async () => {
    backendReplies(Response.json({ counts: { "730": "many" } }));

    await assert.rejects(progress.getPlayerCounts([730]), /Unexpected response shape/);
  });

  for (const [players, text] of [
    [0, "0 playing"],
    [999, "999 playing"],
    [1_000, "1 k playing"],
    [1_260, "1.3 k playing"],
    [12_400, "12 k playing"],
    [999_400, "999 k playing"],
    [1_000_000, "1 M playing"],
    [2_340_000, "2.3 M playing"],
  ] as const) {
    it(`formats ${players} as "${text}"`, () => {
      assert.equal(progress.formatPlayers(players), text);
    });
  }
});

describe("display helpers", () => {
  it("places the xp within the current level", () => {
    assert.equal(progress.levelPercent(REPORT), 50);
    assert.equal(progress.levelPercent({ ...REPORT, xp: 1_000 }), 0);
    assert.equal(progress.levelPercent({ ...REPORT, xp: 9_000 }), 100);
    assert.equal(progress.levelPercent({ ...REPORT, xp: null }), null);
    assert.equal(progress.levelPercent({ ...REPORT, nextLevelXp: 1_400 }), null);
  });

  it("names each privacy state", () => {
    assert.deepEqual(
      (["public", "friendsOnly", "private", "unknown"] as const).map(progress.privacyLabel),
      ["Public", "Friends only", "Private", "Unknown"],
    );
  });

  it("labels complete and partial card sets", () => {
    const [complete, partial] = REPORT.cardSets?.closest ?? [];
    assert.ok(complete && partial);
    assert.equal(progress.cardSetLabel(complete), "8 / 8 · ready to craft");
    assert.equal(progress.cardSetLabel(partial), "3 / 8 cards");
    assert.equal(
      progress.cardSetLabel({ ...complete, total: null, collected: null }),
      "Ready to craft",
    );
    assert.equal(
      progress.cardSetLabel({ ...partial, total: null, collected: null }),
      "Some cards · count unknown",
    );
  });
});
