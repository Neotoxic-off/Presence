import assert from "node:assert/strict";
import { afterEach, beforeEach, describe, it, mock } from "node:test";

import * as sessions from "./sessions.ts";

const sent: [string, string][] = [];

/** Answers each fetch with the next response, recording method and URL. */
function backendReplies(...responses: Response[]): void {
  mock.method(globalThis, "fetch", (input: string | URL | Request, init?: RequestInit) => {
    sent.push([init?.method ?? "GET", input instanceof Request ? input.url : input.toString()]);
    const response = responses.shift();
    return response ? Promise.resolve(response) : Promise.reject(new TypeError("fetch failed"));
  });
}

beforeEach(() => {
  sent.length = 0;
});

afterEach(() => {
  mock.restoreAll();
});

const SESSION: sessions.SignInSession = {
  id: "0011223344556677",
  device: "Mozilla/5.0 (Windows NT 10.0; Win64; x64) Firefox/140.0",
  createdAt: "2026-12-12T10:00:00Z",
  lastSeenAt: "2026-12-18T09:00:00Z",
  current: true,
};

describe("listSessions", () => {
  it("reads the list", async () => {
    backendReplies(
      Response.json([SESSION, { ...SESSION, id: "ff", device: null, current: false }]),
    );

    assert.deepEqual(await sessions.listSessions(), [
      SESSION,
      { ...SESSION, id: "ff", device: null, current: false },
    ]);
  });

  it("rejects a body that does not match", async () => {
    backendReplies(Response.json([{ ...SESSION, current: "yes" }]));

    await assert.rejects(sessions.listSessions());
  });
});

describe("revoking", () => {
  it("ends one session by its id, then every other one", async () => {
    backendReplies(new Response(null, { status: 204 }), new Response(null, { status: 204 }));

    await sessions.revokeSession("ab/cd");
    await sessions.revokeOtherSessions();

    assert.deepEqual(sent, [
      ["DELETE", "/api/auth/sessions/ab%2Fcd"],
      ["POST", "/api/auth/sessions/revoke-others"],
    ]);
  });
});

describe("deviceLabel", () => {
  const cases: [string, string | null, string][] = [
    [
      "Chrome on Windows",
      "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0 Safari/537.36",
      "Chrome on Windows",
    ],
    [
      "Edge before Chrome",
      "Mozilla/5.0 (Windows NT 10.0) AppleWebKit/537.36 Chrome/131.0 Safari/537.36 Edg/131.0",
      "Edge on Windows",
    ],
    [
      "Safari on iOS",
      "Mozilla/5.0 (iPhone; CPU iPhone OS 18_2 like Mac OS X) AppleWebKit/605.1.15 Version/18.2 Mobile/15E148 Safari/604.1",
      "Safari on iOS",
    ],
    [
      "Firefox on Android before Linux",
      "Mozilla/5.0 (Android 15; Mobile; rv:140.0) Gecko/140.0 Firefox/140.0",
      "Firefox on Android",
    ],
    [
      "Opera on macOS",
      "Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) Chrome/131.0 Safari/537.36 OPR/116.0",
      "Opera on macOS",
    ],
    ["a system alone", "SomeApp (X11; Linux x86_64)", "Linux"],
    ["neither", "curl/8.11", "Unknown device"],
    ["no User-Agent", null, "Unknown device"],
  ];

  for (const [name, agent, expected] of cases) {
    it(name, () => {
      assert.equal(sessions.deviceLabel(agent), expected);
    });
  }
});
