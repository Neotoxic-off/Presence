import assert from "node:assert/strict";
import { afterEach, describe, it, mock } from "node:test";

import * as fleet from "./fleet.ts";

const NOW = Date.parse("2026-12-13T12:00:00Z");
const DAY_S = 86_400;

function account(overrides: Partial<fleet.AccountMetrics>): fleet.AccountMetrics {
  return {
    username: "alice",
    status: "InGame",
    connection: "Connected",
    tokenState: "ok",
    tokenExpiresAt: NOW / 1000 + 100 * DAY_S,
    connects: 3,
    disconnects: 1,
    sessionConflicts: 0,
    reconnects: 1,
    uptimePercent: 99.5,
    dailyUptime: [null, null, 100, 100, 99, 98.5, 100],
    lastClaimAt: null,
    ...overrides,
  };
}

function webhook(overrides: Partial<fleet.WebhookMetrics>): fleet.WebhookMetrics {
  return {
    id: "w1",
    name: "Main",
    kind: "discord",
    enabled: true,
    lastOk: true,
    lastAt: "2026-12-13T10:00:00Z",
    ...overrides,
  };
}

const REPORT: fleet.FleetReport = {
  online: 1,
  total: 1,
  accounts: [account({})],
  webhooks: [webhook({})],
  process: { activeSessions: 2, uptimeSeconds: 3600, memoryBytes: 104_857_600 },
};

afterEach(() => {
  mock.restoreAll();
});

describe("getFleetMetrics", () => {
  it("reads the admin metrics", async () => {
    const sent: string[] = [];
    mock.method(globalThis, "fetch", (input: string): Promise<Response> => {
      sent.push(input);
      return Promise.resolve(Response.json(REPORT));
    });

    assert.deepEqual(await fleet.getFleetMetrics(), REPORT);
    assert.deepEqual(sent, ["/api/admin/metrics"]);
  });

  it("rejects an account with an unknown connection state", async () => {
    mock.method(globalThis, "fetch", () =>
      Promise.resolve(
        Response.json({ ...REPORT, accounts: [{ ...account({}), connection: "Up" }] }),
      ),
    );

    await assert.rejects(fleet.getFleetMetrics());
  });

  it("rejects a day of uptime that is not a number", async () => {
    mock.method(globalThis, "fetch", () =>
      Promise.resolve(
        Response.json({ ...REPORT, accounts: [{ ...account({}), dailyUptime: ["99"] }] }),
      ),
    );

    await assert.rejects(fleet.getFleetMetrics());
  });

  it("rejects a refusal", async () => {
    mock.method(globalThis, "fetch", () =>
      Promise.resolve(Response.json({ error: "forbidden" }, { status: 403 })),
    );

    await assert.rejects(fleet.getFleetMetrics());
  });
});

describe("accountsNeedingAction", () => {
  it("lists dead or missing tokens, then errors, then dying tokens, each by name", () => {
    const accounts = [
      account({ username: "healthy" }),
      account({
        username: "dying",
        tokenState: "expiring",
        tokenExpiresAt: NOW / 1000 + 3 * DAY_S,
      }),
      account({ username: "zed", status: "Error" }),
      account({ username: "bob", status: "Error" }),
      account({ username: "none", tokenState: "missing" }),
      account({ username: "dead", tokenState: "expired", connection: "Disconnected" }),
    ];

    assert.deepEqual(fleet.accountsNeedingAction(accounts, NOW), [
      { username: "dead", reason: "Token expired", rank: 0, tone: "failed" },
      { username: "none", reason: "No token", rank: 0, tone: "failed" },
      { username: "bob", reason: "In error", rank: 1, tone: "failed" },
      { username: "zed", reason: "In error", rank: 1, tone: "failed" },
      { username: "dying", reason: "Token expires in 3 d", rank: 2, tone: "action" },
    ]);
  });

  it("leaves out accounts stopped on purpose, paused or reconnecting, as Home does", () => {
    const accounts = [
      account({ username: "stopped", status: "Stopped", connection: "Disconnected" }),
      account({ username: "paused", status: "Paused", connection: "Disconnected" }),
      account({ username: "retrying", status: "Connecting", connection: "BackingOff" }),
    ];

    assert.deepEqual(fleet.accountsNeedingAction(accounts, NOW), []);
  });

  it("is empty when every account runs fine", () => {
    assert.deepEqual(fleet.accountsNeedingAction([account({})], NOW), []);
  });
});

describe("healthHref", () => {
  it("opens the account on its Health tab", () => {
    assert.equal(fleet.healthHref("a b"), "/accounts/a%20b?tab=health");
  });
});

describe("webhookSummary", () => {
  const cases: [string, fleet.WebhookMetrics[], string][] = [
    ["no integration", [], "None"],
    ["only disabled ones", [webhook({ enabled: false, lastOk: false })], "None"],
    ["all delivered or not tried yet", [webhook({}), webhook({ lastOk: null })], "All OK"],
    [
      "one failing",
      [webhook({ lastOk: false }), webhook({}), webhook({ enabled: false, lastOk: false })],
      "1 of 2 failing",
    ],
  ];

  for (const [name, webhooks, expected] of cases) {
    it(`reads ${expected} for ${name}`, () => {
      assert.equal(fleet.webhookSummary(webhooks), expected);
    });
  }
});

describe("failingWebhooks", () => {
  it("keeps the enabled integrations whose last post failed", () => {
    const failed = webhook({ id: "w2", lastOk: false });

    assert.deepEqual(
      fleet.failingWebhooks([
        webhook({}),
        failed,
        webhook({ lastOk: null }),
        webhook({ id: "w3", enabled: false, lastOk: false }),
      ]),
      [failed],
    );
  });
});

describe("uptimeTone", () => {
  const cases: [number | null, fleet.Tone][] = [
    [100, "ok"],
    [99, "ok"],
    [98.9, "action"],
    [90, "action"],
    [89.9, "failed"],
    [0, "failed"],
    [null, "none"],
  ];

  for (const [percent, expected] of cases) {
    it(`colours ${String(percent)} % as ${expected}`, () => {
      assert.equal(fleet.uptimeTone(percent), expected);
    });
  }
});

describe("formatMegabytes", () => {
  it("rounds to whole megabytes", () => {
    assert.equal(fleet.formatMegabytes(157_286_400), "150 MB");
  });
});
