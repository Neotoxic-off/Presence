import assert from "node:assert/strict";
import { describe, it } from "node:test";

import { formatHours, formatMoney, formatRelativeTime } from "./format.ts";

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
    ["minutes", "2026-12-12T11:55:00Z", "5 minutes ago"],
    ["hours", "2026-12-12T09:00:00Z", "3 hours ago"],
    ["one day is yesterday", "2026-12-11T12:00:00Z", "yesterday"],
    ["weeks", "2026-11-28T12:00:00Z", "2 weeks ago"],
    ["months", "2026-09-01T12:00:00Z", "3 months ago"],
    ["years", "2024-12-01T12:00:00Z", "2 years ago"],
    ["a future date", "2026-12-12T14:00:00Z", "in 2 hours"],
    ["the backend's round-trip format", "2026-12-12T11:00:00.0000000+00:00", "1 hour ago"],
    ["an unreadable date comes back as is", "soon", "soon"],
  ];

  for (const [name, iso, expected] of cases) {
    it(name, () => {
      assert.equal(formatRelativeTime(iso, now), expected);
    });
  }
});
