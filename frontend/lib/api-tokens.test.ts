import assert from "node:assert/strict";
import { afterEach, beforeEach, describe, it, mock } from "node:test";

import * as tokens from "./api-tokens.ts";

const sent: [string, string, string | null][] = [];

/** Answers each fetch with the next response; a fetch past the last one fails like a dead network. */
function backendReplies(...responses: Response[]): void {
  mock.method(
    globalThis,
    "fetch",
    (input: string | URL | Request, init?: RequestInit): Promise<Response> => {
      sent.push([
        init?.method ?? "GET",
        input instanceof Request ? input.url : input.toString(),
        typeof init?.body === "string" ? init.body : null,
      ]);
      const response = responses.shift();
      return response ? Promise.resolve(response) : Promise.reject(new TypeError("fetch failed"));
    },
  );
}

beforeEach(() => {
  sent.length = 0;
});

afterEach(() => {
  mock.restoreAll();
});

const TOKEN: tokens.ApiToken = {
  id: "t1",
  name: "Home Assistant",
  userId: "u1",
  username: "admin",
  role: "Operator",
  createdAt: "2026-12-12T10:00:00Z",
  expiresAt: "2027-03-12T10:00:00Z",
  lastUsedAt: null,
  tail: "AbCd",
};

describe("API token endpoints", () => {
  it("listApiTokens reads and validates the list", async () => {
    backendReplies(Response.json([TOKEN]));

    assert.deepEqual(await tokens.listApiTokens(), [TOKEN]);
    assert.deepEqual(sent, [["GET", "/api/tokens", null]]);
  });

  it("createApiToken posts the name, role and lifetime and reads the secret", async () => {
    const created = { apiToken: TOKEN, token: "prs_secret" };
    backendReplies(Response.json(created, { status: 201 }));

    assert.deepEqual(await tokens.createApiToken("Home Assistant", "Operator", 90), created);
    assert.deepEqual(sent, [
      ["POST", "/api/tokens", '{"name":"Home Assistant","role":"Operator","expiresInDays":90}'],
    ]);
  });

  it("revokeApiToken deletes by escaped id", async () => {
    backendReplies(new Response(null, { status: 204 }));

    await tokens.revokeApiToken("a/b");

    assert.deepEqual(sent, [["DELETE", "/api/tokens/a%2Fb", null]]);
  });

  it("rejects a token of an unknown role", async () => {
    backendReplies(Response.json([{ ...TOKEN, role: "Root" }]));

    await assert.rejects(tokens.listApiTokens(), /Unexpected response shape/);
  });
});

describe("tokenRoles", () => {
  const cases: [Parameters<typeof tokens.tokenRoles>[0], string[]][] = [
    ["Admin", ["Operator", "Admin"]],
    ["Operator", ["Operator"]],
    ["Visitor", []],
    [undefined, []],
  ];

  for (const [role, expected] of cases) {
    it(`offers ${String(role)} the roles ${expected.join(", ") || "none"}`, () => {
      assert.deepEqual(tokens.tokenRoles(role), expected);
    });
  }
});
