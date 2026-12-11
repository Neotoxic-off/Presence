import assert from "node:assert/strict";
import { describe, it } from "node:test";

import { clientAddressOf, sessionCookieOptions } from "./session.ts";

describe("clientAddressOf", () => {
  const cases: [string, Record<string, string>, string][] = [
    ["takes the only forwarded address", { "x-forwarded-for": "192.168.1.10" }, "192.168.1.10"],
    [
      "takes the entry the proxy appended, not a client-sent one",
      { "x-forwarded-for": " 6.6.6.6 , 192.168.1.10 " },
      "192.168.1.10",
    ],
    ["falls back on a trailing empty entry", { "x-forwarded-for": "6.6.6.6," }, "unknown"],
    ["falls back without the header", {}, "unknown"],
    ["falls back on an empty header", { "x-forwarded-for": " " }, "unknown"],
    ["caps the length", { "x-forwarded-for": "a".repeat(100) }, "a".repeat(64)],
  ];

  for (const [name, headers, expected] of cases) {
    it(name, () => {
      assert.equal(clientAddressOf(new Headers(headers)), expected);
    });
  }
});

describe("sessionCookieOptions", () => {
  const cases: [string, string | null, boolean][] = [
    ["plain HTTP without proxy is not secure", null, false],
    ["proxy over HTTP is not secure", "http", false],
    ["proxy over HTTPS is secure", "https", true],
    ["first hop decides in a proxy chain", "https, http", true],
    ["scheme is case-insensitive", "HTTPS", true],
  ];

  for (const [name, forwardedProto, secure] of cases) {
    it(name, () => {
      assert.equal(sessionCookieOptions(forwardedProto).secure, secure);
    });
  }

  it("is httpOnly, SameSite=Strict, site-wide and lasts 30 days", () => {
    const { httpOnly, sameSite, path, maxAge } = sessionCookieOptions(null);
    assert.deepEqual(
      { httpOnly, sameSite, path, maxAge },
      {
        httpOnly: true,
        sameSite: "strict",
        path: "/",
        maxAge: 2_592_000,
      },
    );
  });
});
