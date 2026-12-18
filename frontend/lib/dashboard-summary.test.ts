import assert from "node:assert/strict";
import { describe, it } from "node:test";

import type { Account, AccountStatus } from "./api.ts";
import {
  type AttentionFix,
  attentionFix,
  needYouLabel,
  needsAttention,
  statusSummary,
} from "./dashboard-summary.ts";

type AttentionInput = Pick<Account, "status" | "tokenState" | "health">;

const HEALTHY: AttentionInput = { status: "InGame", tokenState: "ok", health: null };

describe("needsAttention", () => {
  const cases: [string, AttentionInput, boolean][] = [
    ["a healthy account does not", HEALTHY, false],
    ["a worker in error does", { ...HEALTHY, status: "Error" }, true],
    ["an expired token does", { ...HEALTHY, tokenState: "expired" }, true],
    ["a missing token does", { ...HEALTHY, tokenState: "missing" }, true],
    ["an expiring token does", { ...HEALTHY, tokenState: "expiring" }, true],
    [
      "Family View on does",
      {
        ...HEALTHY,
        health: {
          walletCents: null,
          walletCurrency: null,
          vacBannedApps: null,
          isLimited: null,
          familyView: true,
        },
      },
      true,
    ],
    [
      "Family View off does not",
      {
        ...HEALTHY,
        health: {
          walletCents: null,
          walletCurrency: null,
          vacBannedApps: null,
          isLimited: null,
          familyView: false,
        },
      },
      false,
    ],
  ];

  for (const [name, account, expected] of cases) {
    it(name, () => {
      assert.equal(needsAttention(account), expected);
    });
  }
});

describe("attentionFix", () => {
  const cases: [string, AttentionInput, AttentionFix][] = [
    ["re-links an expired token", { ...HEALTHY, tokenState: "expired" }, "relink"],
    [
      "re-links a dying token even in error",
      { status: "Error", tokenState: "expiring", health: null },
      "relink",
    ],
    ["restarts a worker in error", { ...HEALTHY, status: "Error" }, "restart"],
    ["opens Health for anything else", HEALTHY, "health"],
  ];

  for (const [name, account, expected] of cases) {
    it(name, () => {
      assert.equal(attentionFix(account), expected);
    });
  }
});

describe("needYouLabel", () => {
  const cases: [number, string][] = [
    [1, "1 needs you"],
    [2, "2 need you"],
    [12, "12 need you"],
  ];

  for (const [count, expected] of cases) {
    it(`reads ${count} as "${expected}"`, () => {
      assert.equal(needYouLabel(count), expected);
    });
  }
});

describe("statusSummary", () => {
  const cases: [string, AccountStatus[], string][] = [
    ["no account is an empty sentence", [], ""],
    ["one state", ["Stopped"], "1 stopped"],
    ["counts each state", ["InGame", "Stopped", "InGame"], "2 in-game, 1 stopped"],
    [
      "follows a fixed order, not the list order",
      ["Error", "Paused", "Connecting", "InGame"],
      "1 in-game, 1 connecting, 1 paused, 1 in error",
    ],
    [
      "names every other state",
      ["Authenticating", "PlayingElsewhere", "InUseElsewhere"],
      "1 authenticating, 1 playing elsewhere, 1 in use elsewhere",
    ],
  ];

  for (const [name, statuses, expected] of cases) {
    it(name, () => {
      assert.equal(statusSummary(statuses), expected);
    });
  }
});
