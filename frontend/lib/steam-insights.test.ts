import assert from "node:assert/strict";
import { afterEach, beforeEach, describe, it, mock } from "node:test";

import { ApiError } from "./api.ts";
import * as insights from "./steam-insights.ts";

const sent: [string, string][] = [];

/** Answers each fetch with the next response; a fetch past the last one fails like a dead network. */
function backendReplies(...responses: Response[]): void {
  mock.method(
    globalThis,
    "fetch",
    (input: string | URL | Request, init?: RequestInit): Promise<Response> => {
      sent.push([init?.method ?? "GET", input instanceof Request ? input.url : input.toString()]);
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

const SECURITY: insights.SecurityReport = {
  steamGuard: "mobile",
  sessions: [
    {
      id: "1",
      deviceName: "Presence",
      platform: "Windows",
      lastSeen: "2026-12-12T10:00:00.0000000+00:00",
      location: null,
      isPresence: true,
    },
    {
      id: "2",
      deviceName: "Pixel 9",
      platform: "Mobile",
      lastSeen: null,
      location: "Paris, FR",
      isPresence: false,
    },
  ],
};

const POINTS: insights.PointsReport = {
  balance: 12_400,
  freeItems: [
    {
      defid: 7,
      name: "Winter sticker",
      type: "Sticker",
      imageUrl: "https://cdn.akamai.steamstatic.com/a.png",
    },
    { defid: 8, name: "Frame", type: "AvatarFrame", imageUrl: null },
  ],
};

const CLAIM: insights.PointsClaimResult = {
  claimed: ["Winter sticker"],
  message: "Claimed 1 item",
};

const INVENTORY: insights.InventoryReport = {
  cards: 12,
  foilCards: 1,
  boosterPacks: 2,
  gems: 450,
  backgrounds: 3,
  emoticons: 9,
  estimatedValue: { amountCents: 1234, currency: "EUR", pricedItems: 20, totalItems: 27 },
  fetchedAt: "2026-12-12T10:00:00.0000000+00:00",
};

const FAMILY: insights.FamilyReport = {
  inFamily: true,
  name: "Home",
  members: [
    { steamId: "765", name: "Mum", role: "adult" },
    { steamId: "766", name: null, role: "child" },
  ],
  sharedAppCount: 140,
  borrowedIdledApps: [{ appId: 620, ownerSteamId: "765" }],
};

describe("insight endpoints", () => {
  const cases: [string, () => Promise<unknown>, string, string, unknown][] = [
    [
      "getSecurity",
      (): Promise<unknown> => insights.getSecurity("a b"),
      "GET",
      "/api/accounts/a%20b/security",
      SECURITY,
    ],
    [
      "getPoints",
      (): Promise<unknown> => insights.getPoints("alice"),
      "GET",
      "/api/accounts/alice/points",
      POINTS,
    ],
    [
      "claimPointsItems",
      (): Promise<unknown> => insights.claimPointsItems("alice"),
      "POST",
      "/api/accounts/alice/points/claim",
      CLAIM,
    ],
    [
      "getInventory",
      (): Promise<unknown> => insights.getInventory("alice"),
      "GET",
      "/api/accounts/alice/inventory",
      INVENTORY,
    ],
    [
      "getInventory without a value yet",
      (): Promise<unknown> => insights.getInventory("alice"),
      "GET",
      "/api/accounts/alice/inventory",
      { ...INVENTORY, estimatedValue: null },
    ],
    [
      "getFamily",
      (): Promise<unknown> => insights.getFamily("alice"),
      "GET",
      "/api/accounts/alice/family",
      FAMILY,
    ],
    [
      "getFamily outside a family",
      (): Promise<unknown> => insights.getFamily("alice"),
      "GET",
      "/api/accounts/alice/family",
      { inFamily: false, name: null, members: [], sharedAppCount: 0, borrowedIdledApps: [] },
    ],
  ];

  for (const [name, call, method, url, reply] of cases) {
    it(`${name} reads and validates the reply`, async () => {
      backendReplies(Response.json(reply));

      const result = await call();

      assert.deepEqual({ result, sent }, { result: reply, sent: [[method, url]] });
    });
  }

  it("revokeSession posts to the encoded session id and accepts a 204", async () => {
    backendReplies(new Response(null, { status: 204 }));

    await insights.revokeSession("alice", "a/b");

    assert.deepEqual(sent, [["POST", "/api/accounts/alice/security/sessions/a%2Fb/revoke"]]);
  });
});

describe("malformed insight replies", () => {
  const cases: [string, () => Promise<unknown>, unknown][] = [
    [
      "an unknown Steam Guard state",
      (): Promise<unknown> => insights.getSecurity("alice"),
      { ...SECURITY, steamGuard: "sms" },
    ],
    [
      "a session without isPresence",
      (): Promise<unknown> => insights.getSecurity("alice"),
      { steamGuard: "none", sessions: [{ id: "1", deviceName: "x", platform: "y" }] },
    ],
    [
      "an item image that is not https",
      (): Promise<unknown> => insights.getPoints("alice"),
      {
        ...POINTS,
        freeItems: [{ defid: 1, name: "x", type: "y", imageUrl: "javascript:alert(1)" }],
      },
    ],
    [
      "a balance sent as text",
      (): Promise<unknown> => insights.getPoints("alice"),
      { ...POINTS, balance: "12" },
    ],
    [
      "a claim result without a message",
      (): Promise<unknown> => insights.claimPointsItems("alice"),
      { claimed: [] },
    ],
    [
      "a malformed currency code",
      (): Promise<unknown> => insights.getInventory("alice"),
      { ...INVENTORY, estimatedValue: { ...INVENTORY.estimatedValue, currency: "euro" } },
    ],
    [
      "an inventory without fetchedAt",
      (): Promise<unknown> => insights.getInventory("alice"),
      { ...INVENTORY, fetchedAt: undefined },
    ],
    [
      "an unknown family role",
      (): Promise<unknown> => insights.getFamily("alice"),
      { ...FAMILY, members: [{ steamId: "1", name: null, role: "owner" }] },
    ],
    [
      "a borrowed app without its owner",
      (): Promise<unknown> => insights.getFamily("alice"),
      { ...FAMILY, borrowedIdledApps: [{ appId: 620 }] },
    ],
  ];

  for (const [name, call, reply] of cases) {
    it(`rejects ${name}`, async () => {
      backendReplies(Response.json(reply));

      await assert.rejects(call(), { message: /^Unexpected response shape from/ });
    });
  }
});

describe("insightFailureOf", () => {
  const cases: [string, unknown, insights.InsightFailure][] = [
    [
      "a 409 is a stopped account, not an error",
      new ApiError(409, "Conflict", "alice is not running"),
      { kind: "not-running" },
    ],
    [
      "a 502 keeps the backend's message",
      new ApiError(502, "Bad Gateway", "Steam did not answer for security — try again later"),
      { kind: "failed", message: "Steam did not answer for security — try again later" },
    ],
    [
      "a 400 keeps the backend's message",
      new ApiError(400, "Bad Request", "Presence's own session can't be revoked"),
      { kind: "failed", message: "Presence's own session can't be revoked" },
    ],
    [
      "a 404 with a message keeps it",
      new ApiError(404, "Not Found", "no such session"),
      { kind: "failed", message: "no such session" },
    ],
    [
      "a bare 404 is an unknown account",
      new ApiError(404, "Not Found", null),
      { kind: "failed", message: "This account no longer exists" },
    ],
    [
      "a network error keeps its message",
      new TypeError("fetch failed"),
      { kind: "failed", message: "fetch failed" },
    ],
    ["a thrown non-error", "boom", { kind: "failed", message: "Request failed" }],
  ];

  for (const [name, error, expected] of cases) {
    it(name, () => {
      assert.deepEqual(insights.insightFailureOf(error), expected);
    });
  }

  it("maps the status of a real failed call", async () => {
    backendReplies(Response.json({ error: "alice is not running" }, { status: 409 }));

    const failure = await insights.getFamily("alice").then(
      (): null => null,
      (error: unknown): insights.InsightFailure => insights.insightFailureOf(error),
    );

    assert.deepEqual(failure, { kind: "not-running" });
  });
});

describe("estimateNote", () => {
  const cases: [string, number, number, string | null][] = [
    [
      "a partial estimate says how many items are priced",
      20,
      27,
      "Estimate from 20 of 27 items, more prices load on the next refresh",
    ],
    ["a complete estimate needs no note", 27, 27, null],
    ["an empty inventory needs no note", 0, 0, null],
  ];

  for (const [name, pricedItems, totalItems, expected] of cases) {
    it(name, () => {
      assert.equal(
        insights.estimateNote({ amountCents: 0, currency: "EUR", pricedItems, totalItems }),
        expected,
      );
    });
  }
});
