import assert from "node:assert/strict";
import { describe, it } from "node:test";

import {
  isRequestAllowed,
  parseAllowedHosts,
  type GuardHeaders,
} from "./request-guard.ts";

const allowed = parseAllowedHosts("localhost,127.0.0.1,presence.example.com");

function headers(
  host: string | null,
  origin: string | null = null,
  referer: string | null = null,
): GuardHeaders {
  return { host, origin, referer };
}

describe("isRequestAllowed", () => {
  const cases: [string, string, GuardHeaders, boolean][] = [
    ["GET without Host is rejected", "GET", headers(null), false],
    ["GET with empty Host is rejected", "GET", headers(""), false],
    ["GET from allowed host without Origin is allowed", "GET", headers("localhost:1010"), true],
    ["GET ignores the port", "GET", headers("presence.example.com"), true],
    ["GET with other port is allowed", "GET", headers("127.0.0.1:3000"), true],
    ["GET compares host case-insensitively", "GET", headers("Presence.Example.COM:443"), true],
    ["GET from rebound foreign host is rejected", "GET", headers("evil.com:1010"), false],
    ["GET with userinfo trick is rejected", "GET", headers("localhost@evil.com"), false],
    ["GET with allowed host as subdomain prefix is rejected", "GET", headers("localhost.evil.com"), false],
    ["POST without Origin or Referer is rejected", "POST", headers("localhost:1010"), false],
    ["POST with allowed Origin is allowed", "POST", headers("localhost:1010", "http://localhost:1010"), true],
    ["POST with Origin on another port is allowed", "POST", headers("localhost:1010", "http://localhost:3000"), true],
    ["POST with foreign Origin is rejected", "POST", headers("localhost:1010", "https://evil.com"), false],
    ["POST with opaque Origin is rejected", "POST", headers("localhost:1010", "null"), false],
    ["POST falls back to Referer when Origin is missing", "POST", headers("localhost:1010", null, "http://localhost:1010/manage"), true],
    ["POST with foreign Referer is rejected", "POST", headers("localhost:1010", null, "https://evil.com/page"), false],
    ["POST prefers Origin over Referer", "POST", headers("localhost:1010", "https://evil.com", "http://localhost:1010/"), false],
    ["DELETE with foreign Origin is rejected", "DELETE", headers("localhost", "https://evil.com"), false],
    ["PUT with allowed Origin is allowed", "PUT", headers("presence.example.com", "https://presence.example.com"), true],
    ["lowercase patch method still needs Origin", "patch", headers("localhost"), false],
  ];

  for (const [name, method, requestHeaders, expected] of cases) {
    it(name, () => {
      assert.equal(isRequestAllowed(method, requestHeaders, allowed), expected);
    });
  }
});

describe("parseAllowedHosts", () => {
  const cases: [string, string | undefined, string[]][] = [
    ["unset defaults to localhost", undefined, ["localhost", "127.0.0.1"]],
    ["empty defaults to localhost", "", ["localhost", "127.0.0.1"]],
    ["blank entries default to localhost", " , ", ["localhost", "127.0.0.1"]],
    ["trims, lowercases and drops ports", " Presence.Example.com:443 ,localhost", ["presence.example.com", "localhost"]],
  ];

  for (const [name, value, expected] of cases) {
    it(name, () => {
      assert.deepEqual([...parseAllowedHosts(value)], expected);
    });
  }
});
