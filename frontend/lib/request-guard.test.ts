import assert from "node:assert/strict";
import { describe, it } from "node:test";

import { guardHeadersOf, isRequestAllowed, type GuardHeaders } from "./request-guard.ts";

describe("guardHeadersOf", () => {
  it("reads Host, Origin and Referer", () => {
    const headers = new Headers({
      host: "localhost:1010",
      origin: "http://localhost:1010",
      referer: "http://localhost:1010/manage",
    });

    assert.deepEqual(guardHeadersOf(headers), {
      host: "localhost:1010",
      origin: "http://localhost:1010",
      referer: "http://localhost:1010/manage",
    });
  });

  it("reports a missing header as null", () => {
    assert.deepEqual(guardHeadersOf(new Headers()), { host: null, origin: null, referer: null });
  });
});

function headers(
  host: string | null,
  origin: string | null = null,
  referer: string | null = null,
): GuardHeaders {
  return { host, origin, referer };
}

describe("isRequestAllowed", () => {
  const cases: [string, string, GuardHeaders, boolean][] = [
    ["GET without Origin is allowed", "GET", headers("localhost:1010"), true],
    [
      "GET from a foreign Origin is allowed (reads are not CSRF)",
      "GET",
      headers("localhost:1010", "https://evil.com"),
      true,
    ],
    [
      "POST from the same origin is allowed",
      "POST",
      headers("localhost:1010", "http://localhost:1010"),
      true,
    ],
    [
      "POST compares host case-insensitively",
      "POST",
      headers("Presence.Example.com", "https://presence.example.com"),
      true,
    ],
    [
      "POST over HTTPS drops the default port",
      "POST",
      headers("presence.example.com", "https://presence.example.com:443"),
      true,
    ],
    [
      "POST from a foreign Origin is rejected",
      "POST",
      headers("localhost:1010", "https://evil.com"),
      false,
    ],
    [
      "POST from the opaque null Origin is rejected",
      "POST",
      headers("localhost:1010", "null"),
      false,
    ],
    ["POST without Origin or Referer is rejected", "POST", headers("localhost:1010"), false],
    ["POST without Host is rejected", "POST", headers(null, "http://localhost:1010"), false],
    [
      "POST from the same host on another port is rejected",
      "POST",
      headers("localhost:1010", "http://localhost:3000"),
      false,
    ],
    [
      "POST falls back to Referer when Origin is missing",
      "POST",
      headers("localhost:1010", null, "http://localhost:1010/manage"),
      true,
    ],
    [
      "POST with a foreign Referer is rejected",
      "POST",
      headers("localhost:1010", null, "https://evil.com/page"),
      false,
    ],
    [
      "POST prefers Origin over Referer",
      "POST",
      headers("localhost:1010", "https://evil.com", "http://localhost:1010/"),
      false,
    ],
    [
      "Host with userinfo trick is rejected",
      "POST",
      headers("localhost@evil.com", "http://localhost"),
      false,
    ],
    [
      "DELETE from a foreign Origin is rejected",
      "DELETE",
      headers("localhost:1010", "https://evil.com"),
      false,
    ],
    ["lowercase patch method still needs Origin", "patch", headers("localhost:1010"), false],
  ];

  for (const [name, method, requestHeaders, expected] of cases) {
    it(name, () => {
      assert.equal(isRequestAllowed(method, requestHeaders), expected);
    });
  }
});
