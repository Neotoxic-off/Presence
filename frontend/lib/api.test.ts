import assert from "node:assert/strict";
import { afterEach, beforeEach, describe, it, mock } from "node:test";

import * as api from "./api.ts";
import type { SetupState } from "./setup.ts";
import type { Me, User } from "./users.ts";
import { demoAccount, demoAchievements } from "../test/fixtures.ts";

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
    {
      appId: 11,
      name: "Free DLC",
      permanentlyFree: false,
      firstSeen: "2026-01-01",
      packageId: 43,
      baseAppId: 12,
      baseName: "Base",
    },
  ],
  lastRefresh: "2026-01-02T00:00:00Z",
  autoClaim: true,
};

const LICENSES: api.FreeLicenseResult = {
  ok: true,
  granted: [10],
  message: "Granted",
  storeOnly: null,
  needsBaseGame: [11],
};

const CLAIM_ALL: api.ClaimAllResult = {
  accounts: [{ username: "alice", result: LICENSES }],
};

const LINK_START: api.LinkStart = {
  id: "s1",
  qrImage: "data:image/png;base64,AAA",
  expiresAt: "2026-12-12T10:00:00Z",
};

const SCHEDULED_BACKUPS: api.ScheduledBackups = {
  directory: "/data/backups",
  kept: 7,
  backups: [
    {
      name: "presence-backup-20261201-120000.zip",
      createdAt: "2026-12-01T12:00:00+00:00",
      bytes: 2048,
    },
  ],
};

const WEBHOOK: api.Webhook = {
  id: "w1",
  kind: "discord",
  name: "Main",
  hint: "discord.com/…/1234",
  enabled: true,
  createdAt: "2026-12-12T10:00:00Z",
  lastDelivery: { ok: false, at: "2026-12-12T10:05:00Z", error: "HTTP 404" },
};

const SIGNED_WEBHOOK: api.Webhook = {
  ...WEBHOOK,
  kind: "generic",
  hint: "hooks.test · signed",
  lastDelivery: null,
  signingSecret: "ab12",
};

const USER: User = {
  id: "u1",
  username: "bob",
  role: "Visitor",
  accounts: ["alice"],
  mustChangePassword: true,
  createdAt: "2026-12-12T10:00:00Z",
  updatedAt: "2026-12-12T10:00:00Z",
  lastSignInAt: null,
  temporaryPasswordExpired: false,
};

const ME: Me = {
  id: "u1",
  username: "bob",
  role: "Visitor",
  accounts: ["alice"],
  mustChangePassword: false,
  version: "1.0.0",
};

const TEMPORARY = { user: USER, temporaryPassword: "abcd-efgh-jkmn" };

const VISITOR_ACCOUNT: api.VisitorAccount = {
  username: ACCOUNT.username,
  personaName: ACCOUNT.personaName,
  personaState: ACCOUNT.personaState,
  status: ACCOUNT.status,
  appId: ACCOUNT.appId,
  extraAppIds: ACCOUNT.extraAppIds,
  gameName: ACCOUNT.gameName,
  emulatedMinutes: ACCOUNT.emulatedMinutes,
  steamPlaytimeMinutes: ACCOUNT.steamPlaytimeMinutes,
  emulatedByGame: ACCOUNT.emulatedByGame,
  daily: ACCOUNT.daily,
  achievements: ACCOUNT.achievements,
  cardDrops: ACCOUNT.cardDrops,
};

const SETUP: SetupState = { disclaimerAcceptedAt: "2026-12-12T10:00:00Z", completedAt: null };

const NOTIFICATIONS: api.NotificationPage = {
  items: [
    {
      id: 2,
      at: "2026-12-12T10:00:00Z",
      username: "alice",
      title: "New sign-in",
      detail: "Pixel 9",
      level: "warning",
      section: "security",
    },
    {
      id: 1,
      at: "2026-12-12T09:00:00Z",
      username: null,
      title: "Free",
      detail: "",
      level: "info",
      section: "overview",
    },
  ],
  unread: 1,
};

const LINK_PROGRESS: api.LinkProgress = {
  status: "pending",
  qrImage: "data:image/png;base64,BBB",
  username: null,
  error: null,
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
      name: "getScheduledBackups reads the daily backups kept on the server",
      call: () => api.getScheduledBackups(),
      method: "GET",
      url: "/api/backup/scheduled",
      body: null,
      reply: SCHEDULED_BACKUPS,
      expected: SCHEDULED_BACKUPS,
    },
    {
      name: "listWebhooks reads the webhook list",
      call: () => api.listWebhooks(),
      method: "GET",
      url: "/api/settings/webhooks",
      body: null,
      reply: [WEBHOOK],
      expected: [WEBHOOK],
    },
    {
      name: "addWebhook posts the integration and reads the entry with its one-time secret",
      call: () =>
        api.addWebhook({ kind: "generic", name: "Main", url: "https://hooks.test/", signed: true }),
      method: "POST",
      url: "/api/settings/webhooks",
      body: JSON.stringify({
        kind: "generic",
        name: "Main",
        url: "https://hooks.test/",
        signed: true,
      }),
      reply: SIGNED_WEBHOOK,
      expected: SIGNED_WEBHOOK,
    },
    {
      name: "updateWebhook puts the change by escaped id",
      call: () => api.updateWebhook("a/b", { enabled: false }),
      method: "PUT",
      url: "/api/settings/webhooks/a%2Fb",
      body: JSON.stringify({ enabled: false }),
      reply: WEBHOOK,
      expected: WEBHOOK,
    },
    {
      name: "deleteWebhook deletes by escaped id",
      call: () => api.deleteWebhook("a/b"),
      method: "DELETE",
      url: "/api/settings/webhooks/a%2Fb",
      body: null,
      reply: null,
      expected: undefined,
    },
    {
      name: "testWebhook posts to the webhook's test route",
      call: () => api.testWebhook("w1"),
      method: "POST",
      url: "/api/settings/webhooks/w1/test",
      body: null,
      reply: null,
      expected: undefined,
    },
    {
      name: "listVisitorAccounts reads the visitor view of the account list",
      call: () => api.listVisitorAccounts(),
      method: "GET",
      url: "/api/accounts",
      body: null,
      reply: [VISITOR_ACCOUNT],
      expected: [VISITOR_ACCOUNT],
    },
    {
      name: "isBootstrapNeeded reads whether the first admin is still to create",
      call: () => api.isBootstrapNeeded(),
      method: "GET",
      url: "/api/users/bootstrap",
      body: null,
      reply: { needed: true },
      expected: true,
    },
    {
      name: "getMe reads the signed-in user",
      call: () => api.getMe(),
      method: "GET",
      url: "/api/auth/me",
      body: null,
      reply: ME,
      expected: ME,
    },
    {
      name: "changePassword posts the current and the new password",
      call: () => api.changePassword("old password", "new password!"),
      method: "POST",
      url: "/api/auth/password",
      body: JSON.stringify({ currentPassword: "old password", newPassword: "new password!" }),
      reply: null,
      expected: undefined,
    },
    {
      name: "listUsers reads the user list",
      call: () => api.listUsers(),
      method: "GET",
      url: "/api/users",
      body: null,
      reply: [USER],
      expected: [USER],
    },
    {
      name: "createUser posts the name, role and accounts and reads the temporary password",
      call: () => api.createUser("bob", "Visitor", ["alice"]),
      method: "POST",
      url: "/api/users",
      body: JSON.stringify({ username: "bob", role: "Visitor", accounts: ["alice"] }),
      reply: TEMPORARY,
      expected: TEMPORARY,
    },
    {
      name: "updateUser puts the role and accounts by escaped id",
      call: () => api.updateUser("a/b", "Operator", []),
      method: "PUT",
      url: "/api/users/a%2Fb",
      body: JSON.stringify({ role: "Operator", accounts: [] }),
      reply: USER,
      expected: USER,
    },
    {
      name: "resetUserPassword posts to the reset route and reads the temporary password",
      call: () => api.resetUserPassword("u1"),
      method: "POST",
      url: "/api/users/u1/reset-password",
      body: null,
      reply: TEMPORARY,
      expected: TEMPORARY,
    },
    {
      name: "deleteUser deletes by escaped id",
      call: () => api.deleteUser("a/b"),
      method: "DELETE",
      url: "/api/users/a%2Fb",
      body: null,
      reply: null,
      expected: undefined,
    },
    {
      name: "getSetup reads the setup state",
      call: () => api.getSetup(),
      method: "GET",
      url: "/api/setup",
      body: null,
      reply: SETUP,
      expected: SETUP,
    },
    {
      name: "acceptDisclaimer posts to the disclaimer route and reads the state",
      call: () => api.acceptDisclaimer(),
      method: "POST",
      url: "/api/setup/disclaimer",
      body: null,
      reply: SETUP,
      expected: SETUP,
    },
    {
      name: "completeSetup posts to the complete route and reads the state",
      call: () => api.completeSetup(),
      method: "POST",
      url: "/api/setup/complete",
      body: null,
      reply: SETUP,
      expected: SETUP,
    },
    {
      name: "listNotifications reads the items and the unread count",
      call: () => api.listNotifications(),
      method: "GET",
      url: "/api/notifications",
      body: null,
      reply: NOTIFICATIONS,
      expected: NOTIFICATIONS,
    },
    {
      name: "markNotificationsRead posts the newest id seen",
      call: () => api.markNotificationsRead(42),
      method: "POST",
      url: "/api/notifications/read",
      body: '{"upTo":42}',
      reply: null,
      expected: undefined,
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
      name: "startLink posts a null username for a new account",
      call: () => api.startLink(null),
      method: "POST",
      url: "/api/links",
      body: '{"username":null}',
      reply: LINK_START,
      expected: LINK_START,
    },
    {
      name: "startLink posts the username to re-link",
      call: () => api.startLink("alice"),
      method: "POST",
      url: "/api/links",
      body: '{"username":"alice"}',
      reply: LINK_START,
      expected: LINK_START,
    },
    {
      name: "getLink reads the sign-in under the encoded id",
      call: () => api.getLink("a/b"),
      method: "GET",
      url: "/api/links/a%2Fb",
      body: null,
      reply: LINK_PROGRESS,
      expected: LINK_PROGRESS,
    },
    {
      name: "getLink accepts a poll without a new code",
      call: () => api.getLink("s1"),
      method: "GET",
      url: "/api/links/s1",
      body: null,
      reply: { ...LINK_PROGRESS, qrImage: null },
      expected: { ...LINK_PROGRESS, qrImage: null },
    },
    {
      name: "cancelLink deletes the sign-in",
      call: () => api.cancelLink("s1"),
      method: "DELETE",
      url: "/api/links/s1",
      body: null,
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
      name: "startAllAccounts starts every stopped account and names them",
      call: () => api.startAllAccounts(),
      method: "POST",
      url: "/api/accounts/start-all",
      body: null,
      reply: { starting: ["alice", "bob"] },
      expected: ["alice", "bob"],
    },
    {
      name: "stopAllAccounts stops every account",
      call: () => api.stopAllAccounts(),
      method: "POST",
      url: "/api/accounts/stop-all",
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
      name: "claimFreeGamesOnAllAccounts posts no username",
      call: () => api.claimFreeGamesOnAllAccounts(),
      method: "POST",
      url: "/api/free-games/claim",
      body: "{}",
      reply: CLAIM_ALL,
      expected: CLAIM_ALL,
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

  it("carry the status and the backend's own message", async () => {
    backendReplies(Response.json({ error: "alice is not running" }, { status: 409 }));

    await assert.rejects(api.listAccounts(), {
      status: 409,
      backendMessage: "alice is not running",
      message: "alice is not running",
    });
  });

  it("carry no backend message when the body has none", async () => {
    backendReplies(new Response(null, { status: 404, statusText: "Not Found" }));

    await assert.rejects(api.listAccounts(), {
      status: 404,
      backendMessage: null,
      message: "404 Not Found",
    });
  });

  it("reject a body that does not match the expected shape", async () => {
    backendReplies(Response.json([{ username: 1 }]));

    await assert.rejects(api.listAccounts(), {
      name: "Error",
      message: /^Unexpected response shape from/,
    });
  });

  const shapeCases: [string, () => Promise<unknown>, unknown][] = [
    [
      "reject a started sign-in whose code is not an inline PNG",
      (): Promise<unknown> => api.startLink(null),
      { ...LINK_START, qrImage: "javascript:alert(1)" },
    ],
    [
      "reject a polled code that is not an inline PNG",
      (): Promise<unknown> => api.getLink("s1"),
      { ...LINK_PROGRESS, qrImage: "https://evil.test/qr.png" },
    ],
    [
      "reject an unknown sign-in status",
      (): Promise<unknown> => api.getLink("s1"),
      { ...LINK_PROGRESS, status: "x" },
    ],
    [
      "reject a notification of an unknown level",
      (): Promise<unknown> => api.listNotifications(),
      { ...NOTIFICATIONS, items: [{ ...NOTIFICATIONS.items[0], level: "debug" }] },
    ],
    [
      "reject a webhook entry without its hint",
      (): Promise<unknown> => api.listWebhooks(),
      [{ ...WEBHOOK, hint: undefined }],
    ],
    [
      "reject a user of an unknown role",
      (): Promise<unknown> => api.listUsers(),
      [{ ...USER, role: "Root" }],
    ],
    [
      "reject a visitor account without its status",
      (): Promise<unknown> => api.listVisitorAccounts(),
      [{ ...VISITOR_ACCOUNT, status: undefined }],
    ],
    [
      "reject a bootstrap state that is not a boolean",
      (): Promise<unknown> => api.isBootstrapNeeded(),
      { needed: "yes" },
    ],
    [
      "reject a setup state whose date is not a string",
      (): Promise<unknown> => api.getSetup(),
      { ...SETUP, completedAt: 1 },
    ],
    [
      "reject an unknown online status",
      (): Promise<unknown> => api.listAccounts(),
      [{ ...ACCOUNT, onlineStatus: "busy" }],
    ],
    [
      "reject a Family View flag that is not a boolean",
      (): Promise<unknown> => api.listAccounts(),
      [{ ...ACCOUNT, health: { ...ACCOUNT.health, familyView: "on" } }],
    ],
    [
      "reject a health reading without the Family View flag",
      (): Promise<unknown> => api.listAccounts(),
      [{ ...ACCOUNT, health: { ...ACCOUNT.health, familyView: undefined } }],
    ],
  ];

  for (const [name, call, reply] of shapeCases) {
    it(name, async () => {
      backendReplies(Response.json(reply));

      await assert.rejects(call(), { name: "Error", message: /^Unexpected response shape from/ });
    });
  }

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
      message: "Signed out: the session ended",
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
      message: "Signed out: the session ended",
    });

    assert.equal(window.location.href, "http://presence.test/login");
  });
});
