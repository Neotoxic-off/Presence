import assert from "node:assert/strict";
import { afterEach, beforeEach, describe, it, mock } from "node:test";

import { ApiError } from "./api.ts";
import * as store from "./store-licenses.ts";

const sent: [string, string, string | null][] = [];

/** Answers each fetch with the next response; a fetch past the last one fails like a dead network. */
function backendReplies(...responses: Response[]): void {
  mock.method(
    globalThis,
    "fetch",
    (input: string | URL | Request, init?: RequestInit): Promise<Response> => {
      sent.push([
        init?.method ?? "GET",
        input instanceof Request ? input.url : input.toString(),
        typeof init?.body === "string" ? init.body : null,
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

const NOW = new Date("2026-12-12T12:00:00Z");

const STATUS: store.FreeDlcStatus = {
  pending: 3,
  budgetLeft: 37,
  budgetPerHour: 40,
  resumesAt: null,
  scannedAt: "2026-12-12T11:00:00Z",
};

const OVERVIEW: store.StoreOverview = {
  country: "FR",
  live: true,
  claimed: [
    { appId: 20, name: "Cozy Lantern Soundscape", claimedAt: "2026-12-12T10:00:00Z" },
    { appId: 10, name: null, claimedAt: "2026-12-11T10:00:00Z" },
  ],
  freeDlc: STATUS,
};

describe("store endpoints", () => {
  it("getStoreOverview reads and validates the encoded account's store", async () => {
    backendReplies(Response.json(OVERVIEW));

    const overview = await store.getStoreOverview("a b");

    assert.deepEqual(
      { overview, sent },
      { overview: OVERVIEW, sent: [["GET", "/api/accounts/a%20b/store", null]] },
    );
  });

  it("claimFreeDlc posts and reads the claim", async () => {
    const result = { ok: true, granted: [5], message: "Added 1 game(s)", alreadyOwned: null };
    backendReplies(Response.json(result));

    assert.deepEqual(await store.claimFreeDlc("alice"), result);
    assert.deepEqual(sent, [["POST", "/api/accounts/alice/free-dlc", "{}"]]);
  });

  it("removeClaimedLicenses posts the selected app ids", async () => {
    const result = { removed: [10], failed: { "20": "Steam refused it" }, message: "Removed 1" };
    backendReplies(Response.json(result));

    assert.deepEqual(await store.removeClaimedLicenses("alice", [10, 20]), result);
    assert.deepEqual(sent, [
      ["POST", "/api/accounts/alice/claimed-licenses/remove", '{"appIds":[10,20]}'],
    ]);
  });

  it("a refusal comes back as the backend's own error", async () => {
    backendReplies(
      Response.json(
        { error: "Presence did not add app 30: only licenses it claimed can be removed" },
        { status: 400 },
      ),
    );

    await assert.rejects(
      store.removeClaimedLicenses("alice", [30]),
      (error: unknown) => error instanceof ApiError && error.status === 400,
    );
  });

  it("a malformed overview is rejected", async () => {
    backendReplies(Response.json({ ...OVERVIEW, live: "yes" }));

    await assert.rejects(store.getStoreOverview("alice"), /Unexpected response shape/);
  });
});

describe("countryLabel", () => {
  const cases: [string | null, string | null][] = [
    ["FR", "France (FR)"],
    ["XX", "XX"],
    ["not a code", "not a code"],
    [null, null],
  ];
  for (const [code, expected] of cases) {
    it(`labels ${String(code)} as ${String(expected)}`, () => {
      assert.equal(store.countryLabel(code), expected);
    });
  }
});

describe("freeDlcLine", () => {
  const cases: [string, store.FreeDlcStatus, string][] = [
    ["pending with budget", STATUS, "3 waiting · 37 of 40 licence requests left this hour"],
    [
      "never looked up",
      { ...STATUS, scannedAt: null, pending: 0, budgetLeft: 40 },
      "Not looked up yet · 40 of 40 licence requests left this hour",
    ],
    [
      "nothing left",
      { ...STATUS, pending: 0 },
      "None waiting · 37 of 40 licence requests left this hour",
    ],
    [
      "budget used",
      { ...STATUS, budgetLeft: 0, resumesAt: "2026-12-12T12:22:30Z" },
      "3 waiting · hourly budget used, resumes in 23 min",
    ],
    [
      "budget already free again",
      { ...STATUS, budgetLeft: 0, resumesAt: "2026-12-12T11:59:00Z" },
      "3 waiting · hourly budget used, resumes in 1 min",
    ],
  ];
  for (const [name, status, expected] of cases) {
    it(name, () => {
      assert.equal(store.freeDlcLine(status, NOW), expected);
    });
  }
});

describe("selection helpers", () => {
  it("licenseName falls back to the app id", () => {
    assert.deepEqual(OVERVIEW.claimed.map(store.licenseName), [
      "Cozy Lantern Soundscape",
      "App 10",
    ]);
  });

  it("toggled adds then removes an app", () => {
    assert.deepEqual(store.toggled([1], 2), [1, 2]);
    assert.deepEqual(store.toggled([1, 2], 1), [2]);
  });

  it("afterRemoval keeps only the licences Steam did not remove", () => {
    const left = store.afterRemoval(OVERVIEW.claimed, { removed: [20], failed: {}, message: "" });

    assert.deepEqual(
      left.map((license) => license.appId),
      [10],
    );
  });
});
