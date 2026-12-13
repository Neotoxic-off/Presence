import assert from "node:assert/strict";
import { describe, it } from "node:test";

import {
  bearerTokenOf,
  guardHeadersOf,
  isRequestAllowed,
  type GuardHeaders,
} from "./request-guard.ts";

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
      bearer: false,
    });
  });

  it("reports a missing header as null", () => {
    assert.deepEqual(guardHeadersOf(new Headers()), {
      host: null,
      origin: null,
      referer: null,
      bearer: false,
    });
  });
});

function headers(
  host: string | null,
  origin: string | null = null,
  referer: string | null = null,
  bearer = false,
): GuardHeaders {
  return { host, origin, referer, bearer };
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
    [
      "POST with a bearer token and no Origin is allowed (a script)",
      "POST",
      headers("localhost:1010", null, null, true),
      true,
    ],
    [
      "POST with a bearer token from a foreign Origin is rejected",
      "POST",
      headers("localhost:1010", "https://evil.com", null, true),
      false,
    ],
  ];

  for (const [name, method, requestHeaders, expected] of cases) {
    it(name, () => {
      assert.equal(isRequestAllowed(method, requestHeaders), expected);
    });
  }
});

describe("bearerTokenOf", () => {
  const cases: [string, string | null, string | null][] = [
    ["reads a bearer token", "Bearer prs_abc", "prs_abc"],
    ["ignores the scheme's case and extra spaces", "bearer   prs_abc", "prs_abc"],
    ["ignores another scheme", "Basic dXNlcjpwYXNz", null],
    ["ignores a bearer without a token", "Bearer ", null],
    ["ignores a token with a space inside", "Bearer prs_a prs_b", null],
    ["ignores a missing header", null, null],
  ];

  for (const [name, authorization, expected] of cases) {
    it(name, () => {
      const headers = new Headers(authorization === null ? {} : { authorization });
      assert.equal(bearerTokenOf(headers), expected);
    });
  }

  it("marks the guard headers of a bearer request", () => {
    assert.equal(guardHeadersOf(new Headers({ authorization: "Bearer prs_abc" })).bearer, true);
  });
});
