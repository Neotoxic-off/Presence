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
    ["a session", {}, "admin (Admin, session)"],
    ["a token, without its id", { via: "token:abc", role: "Operator" }, "admin (Operator, token)"],
    [
      "a failed sign-in under an unknown name",
      { username: "unknown", role: "", via: "password" },
      "unknown (password)",
    ],
    ["an anonymous write", { username: "unknown", role: "", via: "" }, "unknown"],
  ];

  for (const [name, change, expected] of actors) {
    it(`names the actor of ${name}`, () => {
      assert.equal(audit.actorLabel({ ...ENTRY, ...change }), expected);
    });
  }

  const actions: [Partial<audit.AuditEntry>, string][] = [
    [{}, "POST /accounts/{username}/stop"],
    [{ method: "DELETE", route: "/api/users/{id}", target: "u2" }, "DELETE /users/{id} · u2"],
    [{ route: "/api/tokens/" }, "POST /tokens"],
    [{ route: "(no route)" }, "POST (no route)"],
    [{ route: "/api/" }, "POST /"],
  ];

  for (const [change, expected] of actions) {
    it(`describes the action as ${expected}`, () => {
      assert.equal(audit.actionLabel({ ...ENTRY, ...change }), expected);
    });
  }

  const results: [number, string][] = [
    [200, "OK 200"],
    [399, "OK 399"],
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
