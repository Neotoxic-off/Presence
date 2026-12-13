import assert from "node:assert/strict";
import { afterEach, describe, it, mock } from "node:test";

import { ApiError } from "./api.ts";
import * as activity from "./activity.ts";

const sent: { method: string; url: string; body: unknown }[] = [];

function backendReplies(...responses: Response[]): void {
  mock.method(
    globalThis,
    "fetch",
    (input: string | URL | Request, init?: RequestInit): Promise<Response> => {
      sent.push({
        method: init?.method ?? "GET",
        url: input instanceof Request ? input.url : input.toString(),
        body: typeof init?.body === "string" ? JSON.parse(init.body) : null,
      });
      const response = responses.shift();
      return response ? Promise.resolve(response) : Promise.reject(new TypeError("fetch failed"));
    },
  );
}

afterEach(() => {
  mock.restoreAll();
  sent.length = 0;
});

const NONE: activity.PendingCounts = {
  gifts: 0,
  friendInvites: 0,
  familyInvites: 0,
  tradeOffers: 0,
  confirmations: 0,
  unread: 0,
};

const REPORT: activity.KeyRedeemReport = {
  status: "done",
  results: [
    { key: "************CCCCC", outcome: "activated", items: ["Portal 2"], detail: null },
    { key: "************DDDDD", outcome: "owned", items: [], detail: null },
  ],
  cooldownUntil: null,
};

describe("listPending", () => {
  it("returns the counts of each running account", async () => {
    const list = [{ username: "alice", pending: { ...NONE, gifts: 2 } }];
    backendReplies(Response.json(list));

    assert.deepEqual(await activity.listPending(), list);
    assert.equal(sent[0]?.url, "/api/activity/pending");
  });

  it("rejects a malformed answer", async () => {
    backendReplies(Response.json([{ username: "alice", pending: { gifts: "2" } }]));

    await assert.rejects(activity.listPending());
  });
});

describe("pendingByUsername", () => {
  it("keys the counts by lower-cased username", () => {
    const counts = { ...NONE, gifts: 1 };

    assert.equal(
      activity.pendingByUsername([{ username: "Alice", pending: counts }]).get("alice"),
      counts,
    );
  });
});

describe("redeemKeys", () => {
  it("posts the raw paste to the account and returns the report", async () => {
    backendReplies(Response.json(REPORT));

    assert.deepEqual(await activity.redeemKeys("a b", "AAAAA-BBBBB-CCCCC"), REPORT);
    assert.deepEqual(sent[0], {
      method: "POST",
      url: "/api/accounts/a%20b/keys",
      body: { keys: "AAAAA-BBBBB-CCCCC" },
    });
  });

  it("surfaces the cooldown message of a 429", async () => {
    backendReplies(
      Response.json({ error: "too many failed keys: try again after 13:00 UTC" }, { status: 429 }),
    );

    await assert.rejects(
      activity.redeemKeys("alice", "AAAAA-BBBBB-CCCCC"),
      (error: unknown) =>
        error instanceof ApiError &&
        error.status === 429 &&
        error.message.includes("try again after 13:00 UTC"),
    );
  });
});

describe("pendingEntries", () => {
  it("lists the non-zero counts with their Steam page, singular or plural", () => {
    const entries = activity.pendingEntries({
      ...NONE,
      gifts: 1,
      friendInvites: 2,
      confirmations: 1,
      unread: 4,
    });

    assert.deepEqual(entries, [
      {
        kind: "gifts",
        count: 1,
        label: "1 gift",
        href: "https://steamcommunity.com/my/inventory/#pending_gifts",
      },
      {
        kind: "friendInvites",
        count: 2,
        label: "2 friend invites",
        href: "https://steamcommunity.com/my/friends/pending",
      },
      { kind: "confirmations", count: 1, label: "1 confirmation", href: null },
      { kind: "unread", count: 4, label: "4 unread notifications", href: null },
    ]);
  });

  it("is empty when nothing waits", () => {
    assert.deepEqual(activity.pendingEntries(NONE), []);
  });
});

describe("pendingTotal and pendingSummary", () => {
  const counts = { ...NONE, familyInvites: 1, tradeOffers: 3, unread: 9 };

  it("count everything but the unread notifications", () => {
    assert.equal(activity.pendingTotal(counts), 4);
    assert.equal(activity.pendingSummary(counts), "1 family invite · 3 trade offers");
  });

  it("are zero and empty when only unread notifications wait", () => {
    assert.equal(activity.pendingTotal({ ...NONE, unread: 2 }), 0);
    assert.equal(activity.pendingSummary({ ...NONE, unread: 2 }), "");
  });
});

describe("previewKeys", () => {
  const cases: [string, string, { keys: number; malformed: number; error: string | null }][] = [
    ["empty paste", "  ", { keys: 0, malformed: 0, error: null }],
    [
      "keys split on commas and lines, duplicates counted once",
      "aaaaa-bbbbb-ccccc,\nAAAAA-BBBBB-CCCCC; DDDDD-EEEEE-FFFFF-GGGGG-HHHHH",
      { keys: 2, malformed: 0, error: null },
    ],
    [
      "NBSP and NEL separate keys, like char.IsWhiteSpace on the backend",
      "AAAAA-BBBBB-CCCCC\u00a0DDDDD-EEEEE-FFFFF\u0085GGGGG-HHHHH-IIIII",
      { keys: 3, malformed: 0, error: null },
    ],
    [
      "a byte-order mark is not a separator, like on the backend",
      "AAAAA-BBBBB-CCCCC\ufeffDDDDD-EEEEE-FFFFF",
      { keys: 0, malformed: 1, error: "1 entry is not a Steam key" },
    ],
    [
      "one malformed entry",
      "AAAAA-BBBBB-CCCCC hello",
      { keys: 1, malformed: 1, error: "1 entry is not a Steam key" },
    ],
    [
      "two malformed entries",
      "a b",
      { keys: 0, malformed: 2, error: "2 entries are not a Steam key" },
    ],
    [
      "eleven keys",
      Array.from(
        { length: 11 },
        (_, index) => `AAAAA-BBBBB-${String(index).padStart(5, "0")}`,
      ).join(" "),
      { keys: 11, malformed: 0, error: "At most 10 keys at a time" },
    ],
    [
      "a paste over the length limit",
      " ".repeat(activity.MAX_KEY_INPUT_LENGTH + 1),
      { keys: 0, malformed: 0, error: "At most 2000 characters at a time" },
    ],
  ];

  for (const [name, text, expected] of cases) {
    it(name, () => {
      assert.deepEqual(activity.previewKeys(text), expected);
    });
  }
});

describe("outcomes", () => {
  const cases: [activity.KeyOutcome, string, "success" | "muted" | "warning"][] = [
    ["activated", "Activated", "success"],
    ["owned", "Already owned", "muted"],
    ["invalid", "Invalid key", "warning"],
    ["used", "Already used", "warning"],
    ["region-locked", "Region locked", "warning"],
    ["rate-limited", "Rate limited", "warning"],
    ["failed", "Failed", "warning"],
    ["skipped", "Not sent", "muted"],
  ];

  for (const [outcome, label, tone] of cases) {
    it(`labels ${outcome}`, () => {
      assert.equal(activity.outcomeLabel(outcome), label);
      assert.equal(activity.outcomeTone(outcome), tone);
    });
  }

  it("summarizes a report by outcome", () => {
    assert.equal(
      activity.redeemSummary([
        ...REPORT.results,
        { key: "*E", outcome: "activated", items: [], detail: null },
      ]),
      "2 activated · 1 already owned",
    );
  });
});

describe("cooldownTime", () => {
  it("gives the local hours and minutes", () => {
    const end = new Date(2026, 11, 12, 14, 5);

    assert.equal(activity.cooldownTime(end.toISOString()), "14:05");
  });
});
