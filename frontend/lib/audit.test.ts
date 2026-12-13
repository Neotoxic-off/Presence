import assert from "node:assert/strict";
import { afterEach, beforeEach, describe, it, mock } from "node:test";

import * as audit from "./audit.ts";

const sent: string[] = [];

function backendReplies(...responses: Response[]): void {
  mock.method(globalThis, "fetch", (input: string | URL | Request): Promise<Response> => {
    sent.push(input instanceof Request ? input.url : input.toString());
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

const ENTRY: audit.AuditEntry = {
  time: "2026-12-12T10:00:00Z",
  userId: "u1",
  username: "admin",
  role: "Admin",
  via: "session",
  method: "POST",
  route: "/api/accounts/{username}/stop",
  account: "alice",
  target: null,
  status: 200,
  client: "203.0.113.10",
  targetName: null,
};

const PAGE: audit.AuditPage = { entries: [ENTRY], total: 1, page: 1, pageSize: 50 };

describe("getAudit", () => {
  const cases: [string, audit.AuditFilter, string][] = [
    ["without filters", {}, "/api/audit"],
    ["with empty filters left out", { user: "", account: "" }, "/api/audit"],
    [
      "with every filter, encoded",
      { user: "u1", account: "a b", page: 2 },
      "/api/audit?user=u1&account=a+b&page=2",
    ],
  ];

  for (const [name, filter, url] of cases) {
    it(`reads ${name}`, async () => {
      backendReplies(Response.json(PAGE));

      assert.deepEqual(await audit.getAudit(filter), PAGE);
      assert.deepEqual(sent, [url]);
    });
  }

  it("rejects an entry without its status", async () => {
    backendReplies(Response.json({ ...PAGE, entries: [{ ...ENTRY, status: "ok" }] }));

    await assert.rejects(audit.getAudit({}), /Unexpected response shape/);
  });
});

describe("audit labels", () => {
  const actors: [string, Partial<audit.AuditEntry>, string][] = [
    ["a session", {}, "Admin"],
    ["a token, without its id", { via: "token:abc", role: "Operator" }, "Operator · via token"],
    [
      "a failed sign-in under an unknown name",
      { username: "unknown", role: "", via: "password" },
      "",
    ],
    ["an anonymous write", { username: "unknown", role: "", via: "" }, ""],
  ];

  for (const [name, change, expected] of actors) {
    it(`suffixes the actor of ${name} with "${expected}"`, () => {
      assert.equal(audit.actorSuffix({ ...ENTRY, ...change }), expected);
    });
  }

  const requests: [Partial<audit.AuditEntry>, string][] = [
    [{}, "POST /accounts/{username}/stop"],
    [{ method: "DELETE", route: "/api/users/{id}", target: "u2" }, "DELETE /users/{id} · u2"],
    [{ route: "/api/tokens/" }, "POST /tokens"],
    [{ route: "(no route)" }, "POST (no route)"],
    [{ route: "/api/" }, "POST /"],
  ];

  for (const [change, expected] of requests) {
    it(`keeps the raw request as ${expected}`, () => {
      assert.equal(audit.actionLabel({ ...ENTRY, ...change }), expected);
    });
  }

  const names: Record<string, string> = { u2: "sam" };
  const sentences: [Partial<audit.AuditEntry>, string][] = [
    [{ route: "/api/accounts/{username}/start", account: "pixelpilgrim" }, "Started pixelpilgrim"],
    [{}, "Stopped alice"],
    [
      { method: "PUT", route: "/api/accounts/{username}", account: null },
      "Changed the settings of an account",
    ],
    [{ route: "/api/auth/login", account: null }, "Signed in"],
    [{ route: "/api/auth/login", account: null, status: 401 }, "Failed to sign in"],
    [{ route: "/api/users/", account: null }, "Created a user"],
    [{ route: "/api/users/", account: null, targetName: "sam" }, "Created user sam"],
    [
      { method: "DELETE", route: "/api/users/{id}", target: "gone", targetName: "kim" },
      "Deleted user kim",
    ],
    [{ route: "/api/tokens/", targetName: "ci" }, "Created API token ci"],
    [{ route: "/api/tokens/" }, "Created an API token"],
    [{ route: "/api/settings/webhooks/", targetName: "Discord" }, "Added integration Discord"],
    [{ route: "/api/settings/webhooks/" }, "Added an integration"],
    [{ route: "/api/links/", targetName: "alice" }, "Started a QR link for alice"],
    [{ route: "/api/links/" }, "Started a QR link"],
    [{ method: "PUT", route: "/api/users/{id}", target: "u2" }, "Changed user sam"],
    [{ route: "/api/users/{id}/reset-password", target: "u2" }, "Reset the password of user sam"],
    [{ method: "DELETE", route: "/api/users/{id}", target: "gone" }, "Deleted a user"],
    [{ method: "DELETE", route: "/api/tokens/{id}", target: "t1" }, "Revoked an API token"],
    [{ route: "/api/settings/webhooks/{id}/test", target: "w1" }, "Tested an integration"],
    [
      { method: "PATCH", route: "/api/accounts/{username}/start" },
      "PATCH /accounts/{username}/start",
    ],
    [{ route: "/api/something/new" }, "POST /something/new"],
    [{ route: "(no route)" }, "POST (no route)"],
  ];

  for (const [change, expected] of sentences) {
    it(`describes ${change.method ?? "POST"} ${change.route ?? ENTRY.route} as "${expected}"`, () => {
      assert.equal(
        audit.describeAction({ ...ENTRY, ...change }, (id) => names[id]),
        expected,
      );
    });
  }

  const results: [number, string][] = [
    [200, "OK"],
    [399, "OK"],
    [400, "Failed 400"],
    [500, "Failed 500"],
  ];

  for (const [status, expected] of results) {
    it(`labels status ${String(status)} as ${expected}`, () => {
      assert.equal(audit.resultLabel(status), expected);
    });
  }

  const pages: [audit.AuditPage, boolean][] = [
    [{ ...PAGE, total: 50, page: 1 }, false],
    [{ ...PAGE, total: 51, page: 1 }, true],
    [{ ...PAGE, total: 101, page: 2 }, true],
    [{ ...PAGE, total: 0, page: 1 }, false],
  ];

  for (const [page, expected] of pages) {
    it(`sees ${expected ? "a" : "no"} next page at page ${String(page.page)} of ${String(page.total)}`, () => {
      assert.equal(audit.hasNextPage(page), expected);
    });
  }
});
