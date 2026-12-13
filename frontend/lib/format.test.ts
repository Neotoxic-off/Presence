import assert from "node:assert/strict";
import { describe, it } from "node:test";

import { formatFullDate, formatHours, formatMoney, formatRelativeTime } from "./format.ts";

describe("formatHours", () => {
  const cases: [string, number, string][] = [
    ["zero is 0 min", 0, "0 min"],
    ["a negative value is 0 min", -5, "0 min"],
    ["NaN is 0 min", Number.NaN, "0 min"],
    ["under a minute rounds to minutes", 0.4, "0 min"],
    ["under an hour shows minutes", 59, "59 min"],
    ["minutes are rounded", 59.6, "60 min"],
    ["one hour switches to hours with a decimal", 60, "1.0 h"],
    ["an hour and a half keeps the decimal", 90, "1.5 h"],
    ["just under ten hours keeps the decimal", 599, "10.0 h"],
    ["ten hours drops the decimal", 600, "10 h"],
    ["many hours are rounded", 6_029, "100 h"],
  ];

  for (const [name, minutes, expected] of cases) {
    it(name, () => {
      assert.equal(formatHours(minutes), expected);
    });
  }
});

describe("formatMoney", () => {
  const cases: [string, number, string, string][] = [
    ["euro cents", 1234, "EUR", "€12.34"],
    ["zero", 0, "USD", "$0.00"],
    ["thousands get a separator", 123_456, "USD", "$1,234.56"],
    ["a code without a symbol keeps the code", 500, "UAH", "UAH 5.00"],
  ];

  for (const [name, cents, currency, expected] of cases) {
    it(name, () => {
      assert.equal(formatMoney(cents, currency).replace(/\u00a0/g, " "), expected);
    });
  }
});

describe("formatRelativeTime", () => {
  const now = new Date("2026-12-12T12:00:00Z");
  const cases: [string, string, string][] = [
    ["a few seconds ago is now", "2026-12-12T11:59:40Z", "now"],
    ["a few seconds ahead is now", "2026-12-12T12:00:20Z", "now"],
    ["exactly one minute ago", "2026-12-12T11:59:00Z", "1 min ago"],
    ["minutes ago", "2026-12-12T11:54:00Z", "6 min ago"],
    ["minutes ahead", "2026-12-12T12:10:00Z", "in 10 min"],
    ["hours ago", "2026-12-12T09:00:00Z", "3 h ago"],
    ["hours ahead", "2026-12-12T14:00:00Z", "in 2 h"],
    ["one day ago is yesterday", "2026-12-11T12:00:00Z", "yesterday"],
    ["one day ahead is tomorrow", "2026-12-13T12:00:00Z", "tomorrow"],
    ["days ago", "2026-12-09T12:00:00Z", "3 d ago"],
    ["days ahead", "2026-12-16T12:00:00Z", "in 4 d"],
    ["weeks", "2026-11-28T12:00:00Z", "2 wk ago"],
    ["months", "2026-09-01T12:00:00Z", "3 mo ago"],
    ["years", "2024-12-01T12:00:00Z", "2 y ago"],
    ["the backend's round-trip format", "2026-12-12T11:00:00.0000000+00:00", "1 h ago"],
    ["an unreadable date comes back as is", "soon", "soon"],
    ["an empty date comes back as is", "", ""],
  ];

  for (const [name, iso, expected] of cases) {
    it(name, () => {
      assert.equal(formatRelativeTime(iso, now), expected);
    });
  }
});

describe("formatFullDate", () => {
  it("shows the date with its year", () => {
    assert.match(formatFullDate("2026-12-12T12:00:00Z"), /2026/);
  });

  it("returns an unreadable date as is", () => {
    assert.equal(formatFullDate("soon"), "soon");
  });
});
