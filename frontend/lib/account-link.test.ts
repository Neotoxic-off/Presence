import assert from "node:assert/strict";
import { describe, it } from "node:test";

import { linkedText, runLinkSession, type LinkClient, type LinkView } from "./account-link.ts";
import { ApiError, type LinkProgress, type LinkStart } from "./api.ts";

const QR_1 = "data:image/png;base64,AAA";
const QR_2 = "data:image/png;base64,BBB";

const EXPIRES_AT = "2026-12-12T10:00:00Z";
const STARTED: LinkStart = { id: "s1", qrImage: QR_1, expiresAt: EXPIRES_AT };

function progress(overrides: Partial<LinkProgress>): LinkProgress {
  return { status: "pending", qrImage: null, username: null, error: null, ...overrides };
}

interface Harness {
  client: LinkClient;
  calls: string[];
  views: LinkView[];
  controller: AbortController;
}

/** A backend that answers start then each poll in order; every call is recorded. */
function harness(
  start: () => Promise<LinkStart>,
  polls: (() => Promise<LinkProgress>)[],
  cancel: () => Promise<void> = () => Promise.resolve(),
): Harness {
  const calls: string[] = [];
  return {
    calls,
    views: [],
    controller: new AbortController(),
    client: {
      start: (username): Promise<LinkStart> => {
        calls.push(`start ${username ?? "new"}`);
        return start();
      },
      poll: (id): Promise<LinkProgress> => {
        calls.push(`poll ${id}`);
        const next = polls.shift();
        assert.ok(next, "polled past the scripted replies");
        return next();
      },
      cancel: (id): Promise<void> => {
        calls.push(`cancel ${id}`);
        return cancel();
      },
    },
  };
}

async function run(
  test: Harness,
  username: string | null = null,
  wait: () => Promise<void> = () => Promise.resolve(),
): Promise<void> {
  await runLinkSession({
    username,
    client: test.client,
    signal: test.controller.signal,
    wait,
    onChange: (view) => test.views.push(view),
  });
}

const started = (): Promise<LinkStart> => Promise.resolve(STARTED);
const reply = (overrides: Partial<LinkProgress>) => (): Promise<LinkProgress> =>
  Promise.resolve(progress(overrides));
const fetchFailed = (): Promise<never> => Promise.reject(new TypeError("fetch failed"));
const notFound = (): Promise<never> => Promise.reject(new ApiError(404, "Not Found", null));
/** Error-shaped but not an Error instance, as a value thrown across realms would be. */
const NOT_AN_ERROR: Error = { name: "Error", message: "boom" };

describe("runLinkSession", () => {
  it("shows each new code, then stops on linked without cancelling", async () => {
    const test = harness(started, [
      reply({ qrImage: QR_2 }),
      reply({ status: "linked", username: "bob" }),
    ]);

    await run(test);

    assert.deepEqual(
      { calls: test.calls, views: test.views },
      {
        calls: ["start new", "poll s1", "poll s1"],
        views: [
          { phase: "starting", qrImage: null, username: null, error: null, expiresAt: null },
          { phase: "pending", qrImage: QR_1, username: null, error: null, expiresAt: EXPIRES_AT },
          { phase: "pending", qrImage: QR_2, username: null, error: null, expiresAt: EXPIRES_AT },
          { phase: "linked", qrImage: QR_2, username: "bob", error: null, expiresAt: EXPIRES_AT },
        ],
      },
    );
  });

  for (const status of ["expired", "failed"] as const) {
    it(`stops on ${status} without cancelling`, async () => {
      const test = harness(started, [reply({ status, error: "Steam said no" })]);

      await run(test, "alice");

      assert.deepEqual(
        { calls: test.calls, last: test.views.at(-1) },
        {
          calls: ["start alice", "poll s1"],
          last: {
            phase: status,
            qrImage: QR_1,
            username: "alice",
            error: "Steam said no",
            expiresAt: EXPIRES_AT,
          },
        },
      );
    });
  }

  const startFailures: [string, Error, string][] = [
    ["the backend's message", new Error("Too many pending sign-ins"), "Too many pending sign-ins"],
    [
      "words for a deleted account",
      new ApiError(404, "Not Found", null),
      "This account no longer exists",
    ],
    ["a generic message for a non-Error", NOT_AN_ERROR, "Request failed"],
  ];

  for (const [name, error, expected] of startFailures) {
    it(`reports a start failure with ${name}`, async () => {
      const test = harness(() => Promise.reject(error), []);

      await run(test);

      assert.deepEqual(
        { calls: test.calls, last: test.views.at(-1) },
        {
          calls: ["start new"],
          last: {
            phase: "failed",
            qrImage: null,
            username: null,
            error: expected,
            expiresAt: null,
          },
        },
      );
    });
  }

  it("retries a failed poll once, then carries on", async () => {
    const test = harness(started, [
      fetchFailed,
      reply({}),
      fetchFailed,
      reply({ status: "linked", username: "bob" }),
    ]);

    await run(test);

    assert.deepEqual(
      { calls: test.calls, phases: test.views.map((view) => view.phase) },
      {
        calls: ["start new", "poll s1", "poll s1", "poll s1", "poll s1"],
        phases: ["starting", "pending", "pending", "linked"],
      },
    );
  });

  const pollFailures: [string, () => Promise<never>, string][] = [
    ["the error's message", fetchFailed, "fetch failed"],
    ["words for a sign-in the backend lost", notFound, "This sign-in is gone — get a new code"],
  ];

  for (const [name, fail, expected] of pollFailures) {
    it(`fails and cancels after two failed polls in a row, with ${name}`, async () => {
      const test = harness(started, [fail, fail]);

      await run(test);

      assert.deepEqual(
        { calls: test.calls, last: test.views.at(-1) },
        {
          calls: ["start new", "poll s1", "poll s1", "cancel s1"],
          last: {
            phase: "failed",
            qrImage: QR_1,
            username: null,
            error: expected,
            expiresAt: EXPIRES_AT,
          },
        },
      );
    });
  }

  it("cancels without another poll when closed while waiting", async () => {
    const test = harness(started, []);

    await run(test, null, () => {
      test.controller.abort();
      return Promise.resolve();
    });

    assert.deepEqual(
      { calls: test.calls, views: test.views.length },
      { calls: ["start new", "cancel s1"], views: 2 },
    );
  });

  it("cancels the sign-in that was starting when closed", async () => {
    const test = harness(() => {
      test.controller.abort();
      return Promise.resolve(STARTED);
    }, []);

    await run(test);

    assert.deepEqual(
      { calls: test.calls, views: test.views.length },
      { calls: ["start new", "cancel s1"], views: 1 },
    );
  });

  it("neither cancels nor reports a link that lands after closing", async () => {
    const test = harness(started, [
      (): Promise<LinkProgress> => {
        test.controller.abort();
        return Promise.resolve(progress({ status: "linked", username: "bob" }));
      },
    ]);

    await run(test);

    assert.deepEqual(
      { calls: test.calls, phases: test.views.map((view) => view.phase) },
      { calls: ["start new", "poll s1"], phases: ["starting", "pending"] },
    );
  });

  it("finishes even when cancelling fails", async () => {
    const test = harness(started, [], () => Promise.reject(new TypeError("fetch failed")));

    await run(test, null, () => {
      test.controller.abort();
      return Promise.resolve();
    });

    assert.deepEqual(test.calls, ["start new", "cancel s1"]);
  });
});

describe("linkedText", () => {
  const cases: [readonly string[], string][] = [
    [[], "Account linked."],
    [["alice"], "Linked alice."],
    [["alice", "bob"], "Linked alice and bob."],
    [["alice", "bob", "carol"], "Linked alice, bob and carol."],
  ];
  for (const [usernames, expected] of cases) {
    it(`${String(usernames.length)} account(s) → ${expected}`, () => {
      assert.equal(linkedText(usernames), expected);
    });
  }
});
