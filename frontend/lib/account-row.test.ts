import assert from "node:assert/strict";
import { describe, it } from "node:test";

import type { Account, AccountHealth, AccountStatus, CardDropGame, TokenState } from "./api.ts";
import {
  displayName,
  dropsChipLabel,
  problemLabel,
  showsUsername,
  statusLine,
  statusText,
  tokenCountdown,
  tokenLabel,
} from "./account-row.ts";

const NOW_MS = Date.UTC(2026, 11, 12);
const DAY_S = 86_400;

describe("statusText", () => {
  const cases: [AccountStatus, string][] = [
    ["InGame", "In-game"],
    ["Paused", "Paused · human break"],
    ["InUseElsewhere", "In use"],
    ["Stopped", "Stopped"],
  ];
  for (const [status, expected] of cases) {
    it(`reads ${status} as "${expected}"`, () => {
      assert.equal(statusText(status), expected);
    });
  }
});

describe("statusLine", () => {
  const cases: [string, Pick<Account, "status" | "lastError">, string][] = [
    ["the bare state without an error", { status: "InGame", lastError: null }, "In-game"],
    ["the bare state for an empty error", { status: "Stopped", lastError: "" }, "Stopped"],
    [
      "the state then the error",
      { status: "Error", lastError: "Logon denied" },
      "Error · Logon denied",
    ],
  ];
  for (const [name, account, expected] of cases) {
    it(`shows ${name}`, () => {
      assert.equal(statusLine(account), expected);
    });
  }
});

describe("displayName", () => {
  const cases: [string, string | null, string][] = [
    ["the persona name when set", "Atlas", "Atlas"],
    ["the trimmed persona name", "  Atlas ", "Atlas"],
    ["the login when no persona is known", null, "atlas.cards"],
    ["the login for a blank persona", "   ", "atlas.cards"],
  ];
  for (const [name, personaName, expected] of cases) {
    it(`is ${name}`, () => {
      assert.equal(displayName({ personaName, username: "atlas.cards" }), expected);
    });
  }
});

describe("showsUsername", () => {
  const cases: [string, string | null, string, boolean][] = [
    ["hides a login equal to the persona", "Kestrel", "kestrel", false],
    ["hides a login that contains the persona", "Atlas", "atlas.cards", false],
    ["hides a login the persona contains", "Orbit 77 fan", "orbit77", false],
    ["hides the login when it is the display name", null, "mintfarm", false],
    ["shows a login unrelated to the persona", "Kestrel", "quiet_pine", true],
    ["shows the login for a persona without letters", "★★★", "nova_idle", true],
  ];
  for (const [name, personaName, username, expected] of cases) {
    it(name, () => {
      assert.equal(showsUsername({ personaName, username }), expected);
    });
  }
});

describe("tokenLabel", () => {
  const cases: [string, TokenState, number | null, string][] = [
    ["an expired token", "expired", null, "Token expired"],
    ["a missing token", "missing", null, "No token"],
    ["an expiring token of unknown date", "expiring", null, "Token expiring"],
    ["an expiring token in days", "expiring", NOW_MS / 1000 + 5 * DAY_S, "Token expires in 5 d"],
    ["a token past its date as expired", "expiring", NOW_MS / 1000 - DAY_S, "Token expired"],
  ];
  for (const [name, state, expiresAt, expected] of cases) {
    it(`reads ${name} as "${expected}"`, () => {
      assert.equal(tokenLabel(state, expiresAt, NOW_MS), expected);
    });
  }
});

describe("tokenCountdown", () => {
  const cases: [TokenState, number | null, string][] = [
    ["ok", NOW_MS / 1000 + 140 * DAY_S, "expires in 5 mo"],
    ["expired", null, "Token expired"],
    ["missing", null, "No token"],
  ];
  for (const [state, expiresAt, expected] of cases) {
    it(`reads a ${state} token as "${expected}"`, () => {
      assert.equal(tokenCountdown(state, expiresAt, NOW_MS), expected);
    });
  }
});

describe("problemLabel", () => {
  const health = (familyView: boolean | null): AccountHealth => ({
    walletCents: null,
    walletCurrency: null,
    vacBannedApps: null,
    isLimited: null,
    familyView,
  });
  const cases: [
    string,
    Pick<Account, "tokenState" | "tokenExpiresAt" | "health">,
    string | null,
  ][] = [
    [
      "nothing for a healthy account",
      { tokenState: "ok", tokenExpiresAt: null, health: null },
      null,
    ],
    [
      "nothing with Family View off",
      { tokenState: "ok", tokenExpiresAt: null, health: health(false) },
      null,
    ],
    [
      "Family View when on",
      { tokenState: "ok", tokenExpiresAt: null, health: health(true) },
      "Family View on",
    ],
    [
      "the token before Family View",
      { tokenState: "expired", tokenExpiresAt: null, health: health(true) },
      "Token expired",
    ],
    [
      "an expiring token's days",
      { tokenState: "expiring", tokenExpiresAt: NOW_MS / 1000 + 2 * DAY_S, health: null },
      "Token expires in 2 d",
    ],
  ];
  for (const [name, account, expected] of cases) {
    it(`flags ${name}`, () => {
      assert.equal(problemLabel(account, NOW_MS), expected);
    });
  }
});

describe("dropsChipLabel", () => {
  const drops = (...counts: number[]): CardDropGame[] =>
    counts.map((dropsRemaining, appId) => ({ appId, dropsRemaining }));
  const cases: [string, boolean, CardDropGame[] | null, string | null][] = [
    ["nothing when not farming", false, drops(4), null],
    ["nothing before the badges are read", true, null, null],
    ["nothing with no drop left", true, drops(0, 0), null],
    ["one drop in the singular", true, drops(1), "1 drop"],
    ["the drops summed across games", true, drops(4, 5), "9 drops"],
  ];
  for (const [name, farmCards, cardDrops, expected] of cases) {
    it(`shows ${name}`, () => {
      assert.equal(dropsChipLabel({ farmCards, cardDrops }), expected);
    });
  }
});
