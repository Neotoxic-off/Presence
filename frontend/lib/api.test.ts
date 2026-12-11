import assert from "node:assert/strict";
import { afterEach, beforeEach, describe, it, mock } from "node:test";

import * as api from "./api.ts";
import { DEMO_USERNAME, demoAccount, demoAchievements } from "./demo.ts";

interface SentRequest {
  method: string;
  url: string;
  contentType: string | null;
  body: BodyInit | null | undefined;
}

let sent: SentRequest[] = [];

function urlOf(input: string | URL | Request): string {
  if (typeof input === "string") {
    return input;
  }
  return input instanceof URL ? input.href : input.url;
}

/** A browser location on /manage whose replace() records the destination like a page load would. */
function fakeLocation(): { href: string; origin: string; replace: (url: URL) => void } {
  const location = {
    href: "http://presence.test/manage",
    origin: "http://presence.test",
    replace(url: URL): void {
      location.href = url.href;
    },
  };
  return location;
}

/** Answers each fetch with the next response; a fetch past the last one fails like a dead network. */
function backendReplies(...responses: Response[]): void {
  mock.method(
    globalThis,
    "fetch",
    (input: string | URL | Request, init?: RequestInit): Promise<Response> => {
      const headers = new Headers(init?.headers);
      sent.push({
        method: init?.method ?? "GET",
        url: urlOf(input),
        contentType: headers.get("content-type"),
        body: init?.body,
      });
      const response = responses.shift();
      return response ? Promise.resolve(response) : Promise.reject(new TypeError("fetch failed"));
    },
  );
}

beforeEach(() => {
  sent = [];
});

afterEach(() => {
  mock.restoreAll();
});

const ACCOUNT: api.Account = { ...demoAccount(), username: "alice" };

const FREE_GAMES: api.FreeGamesResponse = {
  games: [
    { appId: 10, name: "Free", permanentlyFree: false, firstSeen: "2026-01-01", packageId: 42 },
  ],
  lastRefresh: "2026-01-02T00:00:00Z",
  autoClaim: true,
};

const LICENSES: api.FreeLicenseResult = {
  ok: true,
  granted: [10],
  message: "Granted",
  storeOnly: null,
};

const DEMO_LICENSES: api.FreeLicenseResult = {
  ok: true,
  granted: [],
  message: "Demo account — nothing was sent to Steam.",
};

interface EndpointCase {
  name: string;
  call: () => Promise<unknown>;
  method: string;
  url: string;
  body: string | null;
  reply: unknown;
  expected: unknown;
}

const JSON_TYPE = "application/json";

describe("endpoints", () => {
  const cases: EndpointCase[] = [
    {
      name: "listAccounts reads the account list",
      call: () => api.listAccounts(),
      method: "GET",
      url: "/api/accounts",
      body: null,
      reply: [ACCOUNT],
      expected: [ACCOUNT],
    },
    {
      name: "listEvents asks for the given number of events",
      call: () => api.listEvents(5),
      method: "GET",
      url: "/api/events?limit=5",
      body: null,
      reply: [{ timestamp: "t", username: "alice", level: "info", message: "m" }],
      expected: [{ timestamp: "t", username: "alice", level: "info", message: "m" }],
    },
    {
      name: "listEvents defaults to 50 events",
      call: () => api.listEvents(),
      method: "GET",
      url: "/api/events?limit=50",
      body: null,
      reply: [],
      expected: [],
    },
    {
      name: "searchApps encodes the query",
      call: () => api.searchApps("half life&co"),
      method: "GET",
      url: "/api/apps/search?query=half%20life%26co",
      body: null,
      reply: [{ appId: 70, name: "Half-Life" }],
      expected: [{ appId: 70, name: "Half-Life" }],
    },
    {
      name: "browseCatalog sends the query and the page",
      call: () => api.browseCatalog("cs", 2, 30),
      method: "GET",
      url: "/api/apps/catalog?query=cs&page=2&pageSize=30",
      body: null,
      reply: { total: 1, page: 2, pageSize: 30, items: [] },
      expected: { total: 1, page: 2, pageSize: 30, items: [] },
    },
    {
      name: "browseCatalog starts on the first page of 60",
      call: () => api.browseCatalog(""),
      method: "GET",
      url: "/api/apps/catalog?query=&page=0&pageSize=60",
      body: null,
      reply: { total: 0, page: 0, pageSize: 60, items: [] },
      expected: { total: 0, page: 0, pageSize: 60, items: [] },
    },
    {
      name: "createAccount posts the input",
      call: () => api.createAccount({ username: "bob", password: undefined }),
      method: "POST",
      url: "/api/accounts",
      body: '{"username":"bob"}',
      reply: null,
      expected: undefined,
    },
    {
      name: "updateAccount puts the input under the encoded username",
      call: () => api.updateAccount("a b", { autoStart: true }),
      method: "PUT",
      url: "/api/accounts/a%20b",
      body: '{"autoStart":true}',
      reply: null,
      expected: undefined,
    },
    {
      name: "deleteAccount deletes the account",
      call: () => api.deleteAccount("alice"),
      method: "DELETE",
      url: "/api/accounts/alice",
      body: null,
      reply: null,
      expected: undefined,
    },
    {
      name: "startAccount starts the account",
      call: () => api.startAccount("alice"),
      method: "POST",
      url: "/api/accounts/alice/start",
      body: null,
      reply: null,
      expected: undefined,
    },
    {
      name: "stopAccount stops the account",
      call: () => api.stopAccount("alice"),
      method: "POST",
      url: "/api/accounts/alice/stop",
      body: null,
      reply: null,
      expected: undefined,
    },
    {
      name: "pauseAccount pauses the account",
      call: () => api.pauseAccount("alice"),
      method: "POST",
      url: "/api/accounts/alice/pause",
      body: null,
      reply: null,
      expected: undefined,
    },
    {
      name: "resumeAccount resumes the account",
      call: () => api.resumeAccount("alice"),
      method: "POST",
      url: "/api/accounts/alice/resume",
      body: null,
      reply: null,
      expected: undefined,
    },
    {
      name: "listAchievements reads the achievement list",
      call: () => api.listAchievements("alice"),
      method: "GET",
      url: "/api/accounts/alice/achievements",
      body: null,
      reply: demoAchievements(),
      expected: demoAchievements(),
    },
    {
      name: "pinAchievement posts the achievement name",
      call: () => api.pinAchievement("alice", "WIN"),
      method: "POST",
      url: "/api/accounts/alice/pin",
      body: '{"apiName":"WIN"}',
      reply: null,
      expected: undefined,
    },
    {
      name: "pinAchievement posts null to unpin",
      call: () => api.pinAchievement("alice", null),
      method: "POST",
      url: "/api/accounts/alice/pin",
      body: '{"apiName":null}',
      reply: null,
      expected: undefined,
    },
    {
      name: "claimFreeLicenses posts the app ids",
      call: () => api.claimFreeLicenses("alice", [10]),
      method: "POST",
      url: "/api/accounts/alice/licenses",
      body: '{"appIds":[10]}',
      reply: LICENSES,
      expected: LICENSES,
    },
    {
      name: "claimFreeLicenses posts null for the announced games",
      call: () => api.claimFreeLicenses("alice"),
      method: "POST",
      url: "/api/accounts/alice/licenses",
      body: '{"appIds":null}',
      reply: LICENSES,
      expected: LICENSES,
    },
    {
      name: "listFreeGames reads the free games",
      call: () => api.listFreeGames(),
      method: "GET",
      url: "/api/free-games",
      body: null,
      reply: FREE_GAMES,
      expected: FREE_GAMES,
    },
    {
      name: "listOtherStoreGiveaways reads the other stores",
      call: () => api.listOtherStoreGiveaways(),
      method: "GET",
      url: "/api/free-games/other",
      body: null,
      reply: [
        {
          key: "k",
          store: "Epic",
          title: "T",
          url: "u",
          imageUrl: null,
          startDate: "s",
          endDate: "e",
          upcoming: false,
        },
      ],
      expected: [
        {
          key: "k",
          store: "Epic",
          title: "T",
          url: "u",
          imageUrl: null,
          startDate: "s",
          endDate: "e",
          upcoming: false,
        },
      ],
    },
    {
      name: "refreshFreeGames runs a sweep",
      call: () => api.refreshFreeGames(),
      method: "POST",
      url: "/api/free-games/refresh",
      body: null,
      reply: FREE_GAMES,
      expected: FREE_GAMES,
    },
    {
      name: "setFreeGamesAutoClaim posts the switch",
      call: () => api.setFreeGamesAutoClaim(false),
      method: "POST",
      url: "/api/free-games/auto-claim",
      body: '{"enabled":false}',
      reply: FREE_GAMES,
      expected: FREE_GAMES,
    },
    {
      name: "claimFreeGames posts the username",
      call: () => api.claimFreeGames("alice"),
      method: "POST",
      url: "/api/free-games/claim",
      body: '{"username":"alice"}',
      reply: LICENSES,
      expected: LICENSES,
    },
    {
      name: "importAccounts posts the text and the auto-start choice",
      call: () => api.importAccounts("a:b", true),
      method: "POST",
      url: "/api/accounts/import",
      body: '{"text":"a:b","autoStart":true}',
      reply: {
        created: 1,
        skipped: 0,
        results: [{ username: "a", status: "created", detail: null }],
      },
      expected: {
        created: 1,
        skipped: 0,
        results: [{ username: "a", status: "created", detail: null }],
      },
    },
  ];

  for (const { name, call, method, url, body, reply, expected } of cases) {
    it(name, async () => {
      backendReplies(Response.json(reply));

      const result = await call();

      assert.deepEqual(
        {
          result,
          sent: sent.map((request) => [request.method, request.url, request.body ?? null]),
        },
        { result: expected, sent: [[method, url, body]] },
      );
    });
  }

  it("sends JSON bodies as application/json", async () => {
    backendReplies(Response.json(null));

    await api.updateAccount("alice", { farmCards: true });

    assert.equal(sent[0]?.contentType, JSON_TYPE);
  });

  it("restoreBackup uploads the zip as is and reads the restored count", async () => {
    const zip = new File([new Uint8Array([0x50, 0x4b, 0x03, 0x04])], "backup.zip");
    backendReplies(Response.json({ restored: 3 }));

    const result = await api.restoreBackup(zip);

    assert.deepEqual(
      {
        result,
        request: sent.map((request) => [
          request.method,
          request.url,
          request.contentType,
          request.body,
        ]),
      },
      { result: { restored: 3 }, request: [["POST", "/api/restore", "application/zip", zip]] },
    );
  });
});

describe("the demo account", () => {
  const cases: [string, () => Promise<unknown>, unknown][] = [
    [
      "updateAccount is a no-op",
      (): Promise<unknown> => api.updateAccount(DEMO_USERNAME, { autoStart: true }),
      undefined,
    ],
    [
      "deleteAccount is a no-op",
      (): Promise<unknown> => api.deleteAccount(DEMO_USERNAME),
      undefined,
    ],
    ["startAccount is a no-op", (): Promise<unknown> => api.startAccount(DEMO_USERNAME), undefined],
    ["stopAccount is a no-op", (): Promise<unknown> => api.stopAccount(DEMO_USERNAME), undefined],
    ["pauseAccount is a no-op", (): Promise<unknown> => api.pauseAccount(DEMO_USERNAME), undefined],
    [
      "resumeAccount is a no-op",
      (): Promise<unknown> => api.resumeAccount(DEMO_USERNAME),
      undefined,
    ],
    [
      "pinAchievement is a no-op",
      (): Promise<unknown> => api.pinAchievement(DEMO_USERNAME, "DEMO_PLANT"),
      undefined,
    ],
    [
      "listAchievements serves the demo list",
      (): Promise<unknown> => api.listAchievements(DEMO_USERNAME),
      demoAchievements(),
    ],
    [
      "claimFreeLicenses grants nothing",
      (): Promise<unknown> => api.claimFreeLicenses(DEMO_USERNAME, [10]),
      DEMO_LICENSES,
    ],
    [
      "claimFreeGames grants nothing",
      (): Promise<unknown> => api.claimFreeGames(DEMO_USERNAME),
      DEMO_LICENSES,
    ],
  ];

  for (const [name, call, expected] of cases) {
    it(`${name} without calling the backend`, async () => {
      backendReplies();

      const result = await call();

      assert.deepEqual({ result, sent }, { result: expected, sent: [] });
    });
  }
});

describe("failed responses", () => {
  const cases: [string, () => Response, string][] = [
    [
      "reject with the backend's error message",
      (): Response =>
        Response.json({ error: "Account exists" }, { status: 409, statusText: "Conflict" }),
      "Account exists",
    ],
    [
      "fall back to the status line on an empty message",
      (): Response => Response.json({ error: "" }, { status: 409, statusText: "Conflict" }),
      "409 Conflict",
    ],
    [
      "fall back to the status line without an error field",
      (): Response => Response.json({}, { status: 500, statusText: "Internal Server Error" }),
      "500 Internal Server Error",
    ],
    [
      "fall back to the status line on a non-JSON body",
      (): Response => new Response("<html>", { status: 502, statusText: "Bad Gateway" }),
      "502 Bad Gateway",
    ],
    [
      "treat a 401 outside the browser as a plain error",
      (): Response => Response.json({ error: "Invalid session" }, { status: 401 }),
      "Invalid session",
    ],
  ];

  for (const [name, response, message] of cases) {
    it(name, async () => {
      backendReplies(response());

      await assert.rejects(api.listAccounts(), { name: "Error", message });
    });
  }

  it("reject a body that does not match the expected shape", async () => {
    backendReplies(Response.json([{ username: 1 }]));

    await assert.rejects(api.listAccounts(), {
      name: "Error",
      message: /^Unexpected response shape from/,
    });
  });

  it("reject when the network is down", async () => {
    backendReplies();

    await assert.rejects(api.listAccounts(), { name: "TypeError", message: "fetch failed" });
  });
});

describe("a 401 in the browser", () => {
  beforeEach(() => {
    Object.defineProperty(globalThis, "window", {
      configurable: true,
      value: { location: fakeLocation() },
    });
  });

  afterEach(() => {
    Reflect.deleteProperty(globalThis, "window");
  });

  it("clears the session cookie, then redirects to the login page", async () => {
    backendReplies(new Response(null, { status: 401 }), Response.json({ ok: true }));

    await assert.rejects(api.listAccounts(), {
      name: "Error",
      message: "Signed out: invalid admin key",
    });

    assert.deepEqual(
      {
        sent: sent.map((request) => [request.method, request.url]),
        location: window.location.href,
      },
      {
        sent: [
          ["GET", "/api/accounts"],
          ["POST", "/auth/logout"],
        ],
        location: "http://presence.test/login",
      },
    );
  });

  it("still redirects when clearing the cookie fails", async () => {
    backendReplies(new Response(null, { status: 401 }));

    await assert.rejects(api.listAccounts(), {
      name: "Error",
      message: "Signed out: invalid admin key",
    });

    assert.equal(window.location.href, "http://presence.test/login");
  });
});
