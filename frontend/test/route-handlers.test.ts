import assert from "node:assert/strict";
import type { IncomingHttpHeaders, IncomingMessage, ServerResponse } from "node:http";
import { after, beforeEach, describe, it } from "node:test";

import { NextRequest } from "next/server";

import { startServer } from "./local-server.ts";

interface ReceivedRequest {
  method: string;
  url: string;
  headers: IncomingHttpHeaders;
  body: Buffer;
}

type Reply = (response: ServerResponse, request: IncomingMessage) => void;

function jsonReply(status: number, body: unknown): Reply {
  return (response) => {
    response.writeHead(status, { "Content-Type": "application/json" }).end(JSON.stringify(body));
  };
}

const received: ReceivedRequest[] = [];
let reply: Reply = jsonReply(200, {});

// Stands in for the .NET backend: records every request it gets and answers with `reply`.
const backend = await startServer((request: IncomingMessage, response: ServerResponse) => {
  const chunks: Buffer[] = [];
  request.on("data", (chunk: Buffer) => {
    chunks.push(chunk);
  });
  request.on("end", () => {
    received.push({
      method: request.method ?? "",
      url: request.url ?? "",
      headers: request.headers,
      body: Buffer.concat(chunks),
    });
    reply(response, request);
  });
});
process.env["BACKEND_URL"] = backend.url;

// Imported only now: each handler reads BACKEND_URL when it loads.
const apiRoute = await import("../app/api/[...path]/route.ts");
const loginRoute = await import("../app/auth/login/route.ts");
const logoutRoute = await import("../app/auth/logout/route.ts");

after(() => backend.close());

beforeEach(() => {
  received.length = 0;
  reply = jsonReply(200, {});
});

const SITE = "http://localhost:1010";
const SAME_ORIGIN = { host: "localhost:1010", origin: SITE };
const FOREIGN_ORIGIN = { host: "localhost:1010", origin: "https://evil.example" };
const ZIP_BYTES = Buffer.from([0x50, 0x4b, 0x03, 0x04, 0x00, 0xff, 0x0a, 0x0d]);
const UNREACHABLE: Reply = (response) => {
  response.socket?.destroy();
};

function onlyRequest(): ReceivedRequest {
  assert.equal(received.length, 1, "the backend should get exactly one request");
  const [request] = received;
  assert.ok(request);
  return request;
}

/** The headers the backend must never see from the browser. */
function clientHeadersSeen(
  headers: IncomingHttpHeaders,
): Record<string, string | string[] | undefined> {
  return {
    cookie: headers.cookie,
    origin: headers.origin,
    referer: headers.referer,
    "sec-fetch-site": headers["sec-fetch-site"],
    "x-forwarded-for": headers["x-forwarded-for"],
  };
}

const NO_CLIENT_HEADERS = {
  cookie: undefined,
  origin: undefined,
  referer: undefined,
  "sec-fetch-site": undefined,
  "x-forwarded-for": undefined,
};

interface CookieAttributes {
  pair: string | undefined;
  path: boolean;
  maxAge: string | undefined;
  httpOnly: boolean;
  sameSite: string | undefined;
  secure: boolean;
  expired: boolean;
}

function cookieAttributes(setCookie: string | null): CookieAttributes {
  const parts = (setCookie ?? "").split("; ");
  const valueOf = (name: string): string | undefined =>
    parts.find((part) => part.startsWith(`${name}=`))?.slice(name.length + 1);
  return {
    pair: parts[0],
    path: parts.includes("Path=/"),
    maxAge: valueOf("Max-Age"),
    httpOnly: parts.includes("HttpOnly"),
    sameSite: valueOf("SameSite"),
    secure: parts.includes("Secure"),
    expired: parts.includes("Expires=Thu, 01 Jan 1970 00:00:00 GMT"),
  };
}

/** The one Set-Cookie header of `name`, null when the response sets none. */
function cookieNamed(response: Response, name: string): string | null {
  return response.headers.getSetCookie().find((cookie) => cookie.startsWith(`${name}=`)) ?? null;
}

async function jsonOf(response: Response): Promise<unknown> {
  const body: unknown = await response.json();
  return body;
}

function proxied(path: string[], request: NextRequest): Promise<Response> {
  return apiRoute.GET(request, { params: Promise.resolve({ path }) });
}

describe("API proxy route", () => {
  it("forwards the session cookie as X-Session-Token, with the method, query, type and body", async () => {
    const request = new NextRequest(`${SITE}/api/accounts?dry=1`, {
      method: "POST",
      headers: {
        ...SAME_ORIGIN,
        cookie: "presence_session=tok-1",
        "content-type": "application/json",
      },
      body: '{"username":"bob"}',
    });

    await proxied(["accounts"], request);

    const { method, url, headers, body } = onlyRequest();
    assert.deepEqual(
      [method, url, headers["x-session-token"], headers["content-type"], body.toString()],
      ["POST", "/api/accounts?dry=1", "tok-1", "application/json", '{"username":"bob"}'],
    );
  });

  it("forwards no header of the browser as is", async () => {
    const request = new NextRequest(`${SITE}/api/accounts`, {
      method: "POST",
      headers: {
        ...SAME_ORIGIN,
        cookie: "presence_session=tok-1",
        referer: `${SITE}/manage`,
        "sec-fetch-site": "same-origin",
        "x-forwarded-for": "6.6.6.6, 10.0.0.7",
        "x-presence-client-ip": "6.6.6.6",
      },
    });

    await proxied(["accounts"], request);

    const { headers } = onlyRequest();
    assert.deepEqual(
      { ...clientHeadersSeen(headers), "x-presence-client-ip": headers["x-presence-client-ip"] },
      { ...NO_CLIENT_HEADERS, "x-presence-client-ip": undefined },
    );
  });

  it("sends no X-Session-Token without a session cookie", async () => {
    await proxied(["accounts"], new NextRequest(`${SITE}/api/accounts`));

    assert.equal(onlyRequest().headers["x-session-token"], undefined);
  });

  const rejected: [string, string, Record<string, string>][] = [
    ["a POST from another origin", "POST", FOREIGN_ORIGIN],
    ["a DELETE from another origin", "DELETE", FOREIGN_ORIGIN],
    ["a POST without Origin or Referer", "POST", { host: "localhost:1010" }],
  ];

  for (const [name, method, headers] of rejected) {
    it(`rejects ${name} with 403 before reaching the backend`, async () => {
      const response = await proxied(
        ["accounts"],
        new NextRequest(`${SITE}/api/accounts`, { method, headers }),
      );

      assert.deepEqual(
        { status: response.status, body: await jsonOf(response), backendCalls: received.length },
        { status: 403, body: { error: "Forbidden origin" }, backendCalls: 0 },
      );
    });
  }

  it("passes the backup zip through byte for byte, with its type and file name", async () => {
    reply = (response): void => {
      response
        .writeHead(200, {
          "Content-Type": "application/zip",
          "Content-Disposition": 'attachment; filename="presence-backup.zip"',
        })
        .end(ZIP_BYTES);
    };

    const response = await proxied(["backup"], new NextRequest(`${SITE}/api/backup`));

    assert.deepEqual(
      {
        type: response.headers.get("content-type"),
        disposition: response.headers.get("content-disposition"),
        body: Buffer.from(await response.arrayBuffer()),
      },
      {
        type: "application/zip",
        disposition: 'attachment; filename="presence-backup.zip"',
        body: ZIP_BYTES,
      },
    );
  });

  it("uploads the restore zip byte for byte, with its type", async () => {
    const request = new NextRequest(`${SITE}/api/restore`, {
      method: "POST",
      headers: { ...SAME_ORIGIN, "content-type": "application/zip" },
      body: ZIP_BYTES,
    });

    await proxied(["restore"], request);

    const { headers, body } = onlyRequest();
    assert.deepEqual([headers["content-type"], body], ["application/zip", ZIP_BYTES]);
  });

  it("relays the backend's status and Cache-Control", async () => {
    reply = (response): void => {
      response
        .writeHead(409, { "Content-Type": "text/event-stream", "Cache-Control": "no-cache" })
        .end("data: x\n\n");
    };

    const response = await proxied(
      ["accounts", "stream"],
      new NextRequest(`${SITE}/api/accounts/stream`),
    );

    assert.deepEqual(
      [
        response.status,
        response.headers.get("content-type"),
        response.headers.get("cache-control"),
        await response.text(),
      ],
      [409, "text/event-stream", "no-cache", "data: x\n\n"],
    );
  });

  it("labels an untyped backend answer as JSON", async () => {
    reply = (response): void => {
      response.writeHead(200).end("{}");
    };

    const response = await proxied(["accounts"], new NextRequest(`${SITE}/api/accounts`));

    assert.equal(response.headers.get("content-type"), "application/json");
  });

  it("answers a 204 without a body", async () => {
    reply = (response): void => {
      response.writeHead(204).end();
    };

    const response = await proxied(
      ["accounts"],
      new NextRequest(`${SITE}/api/accounts`, { method: "DELETE", headers: SAME_ORIGIN }),
    );

    assert.deepEqual([response.status, response.body], [204, null]);
  });

  it("answers 502 when the backend is unreachable", async () => {
    reply = UNREACHABLE;

    const response = await proxied(["accounts"], new NextRequest(`${SITE}/api/accounts`));

    assert.deepEqual(
      [response.status, await jsonOf(response)],
      [502, { error: "Backend unreachable" }],
    );
  });
});

function loginRequest(body: string, headers: Record<string, string> = SAME_ORIGIN): NextRequest {
  return new NextRequest(`${SITE}/auth/login`, { method: "POST", headers, body });
}

describe("login route", () => {
  it("forwards the key and the last X-Forwarded-For entry as the client address", async () => {
    reply = jsonReply(200, { token: "tok-1" });
    const request = loginRequest('{"key":"s3cret key"}', {
      ...SAME_ORIGIN,
      cookie: "other=1",
      "sec-fetch-site": "same-origin",
      "x-forwarded-for": "6.6.6.6, 10.0.0.7",
      "x-presence-client-ip": "6.6.6.6",
    });

    await loginRoute.POST(request);

    const [login] = received;
    assert.ok(login);
    const { method, url, headers } = login;
    assert.deepEqual(
      [
        method,
        url,
        headers["x-admin-key"],
        headers["x-presence-client-ip"],
        clientHeadersSeen(headers),
      ],
      ["POST", "/api/auth/login", "s3cret key", "10.0.0.7", NO_CLIENT_HEADERS],
    );
  });

  const protocols: [string, Record<string, string>, boolean][] = [
    ["behind HTTPS", { "x-forwarded-proto": "https" }, true],
    ["behind plain HTTP", { "x-forwarded-proto": "http" }, false],
    ["without a reverse proxy", {}, false],
  ];

  for (const [name, proto, secure] of protocols) {
    it(`sets an HttpOnly, SameSite=Strict, 30-day session cookie ${name}`, async () => {
      reply = jsonReply(200, { token: "tok-1" });

      const response = await loginRoute.POST(
        loginRequest('{"key":"k"}', { ...SAME_ORIGIN, ...proto }),
      );

      assert.deepEqual(
        {
          status: response.status,
          body: await jsonOf(response),
          cookie: cookieAttributes(cookieNamed(response, "presence_session")),
        },
        {
          status: 200,
          body: { ok: true },
          cookie: {
            pair: "presence_session=tok-1",
            path: true,
            maxAge: "2592000",
            httpOnly: true,
            sameSite: "strict",
            secure,
            expired: false,
          },
        },
      );
    });
  }

  /** Answers the login with a token, then the setup state with `setup`. */
  function signInThenSetup(setup: Reply): Reply {
    return (response, request) => {
      if (request.url === "/api/setup") {
        setup(response, request);
        return;
      }
      jsonReply(200, { token: "tok-1" })(response, request);
    };
  }

  it("asks the backend for the setup state with the new session token", async () => {
    reply = signInThenSetup(jsonReply(200, { disclaimerAcceptedAt: null, completedAt: null }));

    await loginRoute.POST(loginRequest('{"key":"k"}'));

    const setup = received[1];
    assert.deepEqual(
      [received.length, setup?.method, setup?.url, setup?.headers["x-session-token"]],
      [2, "GET", "/api/setup", "tok-1"],
    );
  });

  it("marks a closed setup with a script-readable cookie that lasts as long as the session", async () => {
    reply = signInThenSetup(
      jsonReply(200, {
        disclaimerAcceptedAt: "2026-12-12T10:00:00Z",
        completedAt: "2026-12-12T10:05:00Z",
      }),
    );

    const response = await loginRoute.POST(loginRequest('{"key":"k"}'));

    assert.deepEqual(cookieAttributes(cookieNamed(response, "presence_setup")), {
      pair: "presence_setup=done",
      path: true,
      maxAge: "2592000",
      httpOnly: false,
      sameSite: "strict",
      secure: false,
      expired: false,
    });
  });

  const openSetups: [string, Reply][] = [
    ["a setup still open", jsonReply(200, { disclaimerAcceptedAt: null, completedAt: null })],
    ["a setup state the backend refuses", jsonReply(500, { error: "boom" })],
    [
      "a setup state that is not JSON",
      (response): void => {
        response.writeHead(200).end("<html>");
      },
    ],
    ["an unreachable setup state", UNREACHABLE],
  ];

  for (const [name, setup] of openSetups) {
    it(`clears the setup cookie and still signs in on ${name}`, async () => {
      reply = signInThenSetup(setup);

      const response = await loginRoute.POST(loginRequest('{"key":"k"}'));

      assert.deepEqual(
        [response.status, cookieAttributes(cookieNamed(response, "presence_setup")).expired],
        [200, true],
      );
    });
  }

  const malformed: [string, string][] = [
    ["a body that is not JSON", "key=k"],
    ["a JSON null", "null"],
    ["a missing key", "{}"],
    ["a key that is not a string", '{"key":42}'],
    ["an empty key", '{"key":""}'],
    ["a key over 1024 characters", JSON.stringify({ key: "k".repeat(1025) })],
    ["a key with a non-ASCII character", JSON.stringify({ key: "café" })],
    ["a key with a control character", JSON.stringify({ key: "a\nb" })],
  ];

  for (const [name, body] of malformed) {
    it(`answers 400 to ${name} without calling the backend`, async () => {
      const response = await loginRoute.POST(loginRequest(body));

      assert.deepEqual(
        { status: response.status, body: await jsonOf(response), backendCalls: received.length },
        { status: 400, body: { error: "Admin key is missing or malformed" }, backendCalls: 0 },
      );
    });
  }

  it("accepts a key of exactly 1024 printable characters", async () => {
    reply = jsonReply(200, { token: "tok-1" });

    const response = await loginRoute.POST(loginRequest(JSON.stringify({ key: "~".repeat(1024) })));

    assert.equal(response.status, 200);
  });

  const refused: [string, Reply, number, string][] = [
    [
      "a rate-limited login",
      jsonReply(429, {}),
      429,
      "Too many failed attempts, try again in a minute",
    ],
    ["a wrong key", jsonReply(401, {}), 401, "Invalid admin key"],
    ["an answer without a token", jsonReply(200, {}), 401, "Invalid admin key"],
    [
      "an answer whose token is not a string",
      jsonReply(200, { token: 5 }),
      401,
      "Invalid admin key",
    ],
    ["an unreachable backend", UNREACHABLE, 502, "Backend unreachable"],
  ];

  for (const [name, backendReply, status, error] of refused) {
    it(`answers ${status} without a cookie to ${name}`, async () => {
      reply = backendReply;

      const response = await loginRoute.POST(loginRequest('{"key":"k"}'));

      assert.deepEqual(
        {
          status: response.status,
          body: await jsonOf(response),
          cookie: response.headers.get("set-cookie"),
        },
        { status, body: { error }, cookie: null },
      );
    });
  }

  it("rejects a login from another origin with 403 before reaching the backend", async () => {
    const response = await loginRoute.POST(loginRequest('{"key":"k"}', FOREIGN_ORIGIN));

    assert.deepEqual([response.status, received.length], [403, 0]);
  });
});

function logoutRequest(headers: Record<string, string>): NextRequest {
  return new NextRequest(`${SITE}/auth/logout`, { method: "POST", headers });
}

describe("logout route", () => {
  it("revokes the session on the backend with its token", async () => {
    await logoutRoute.POST(logoutRequest({ ...SAME_ORIGIN, cookie: "presence_session=tok-1" }));

    const { method, url, headers } = onlyRequest();
    assert.deepEqual(
      [method, url, headers["x-session-token"], clientHeadersSeen(headers)],
      ["POST", "/api/auth/logout", "tok-1", NO_CLIENT_HEADERS],
    );
  });

  const outcomes: [string, Record<string, string>, Reply, number, unknown][] = [
    [
      "after the backend revoked it",
      { cookie: "presence_session=tok-1" },
      jsonReply(204, null),
      200,
      { ok: true },
    ],
    [
      "when the backend says it was already dead",
      { cookie: "presence_session=tok-1" },
      jsonReply(401, {}),
      200,
      { ok: true },
    ],
    ["without a session to revoke", {}, jsonReply(200, {}), 200, { ok: true }],
    [
      "when the backend is unreachable",
      { cookie: "presence_session=tok-1" },
      UNREACHABLE,
      502,
      { error: "Backend unreachable: the session stays valid on the server" },
    ],
  ];

  for (const [name, cookie, backendReply, status, body] of outcomes) {
    it(`deletes the session cookie ${name}`, async () => {
      reply = backendReply;

      const response = await logoutRoute.POST(logoutRequest({ ...SAME_ORIGIN, ...cookie }));

      assert.deepEqual(
        {
          status: response.status,
          body: await jsonOf(response),
          cookie: cookieAttributes(response.headers.get("set-cookie")),
        },
        {
          status,
          body,
          cookie: {
            pair: "presence_session=",
            path: true,
            maxAge: undefined,
            httpOnly: false,
            sameSite: undefined,
            secure: false,
            expired: true,
          },
        },
      );
    });
  }

  it("does not call the backend without a session", async () => {
    await logoutRoute.POST(logoutRequest(SAME_ORIGIN));

    assert.equal(received.length, 0);
  });

  it("rejects a logout from another origin with 403 and keeps the cookie", async () => {
    const response = await logoutRoute.POST(
      logoutRequest({ ...FOREIGN_ORIGIN, cookie: "presence_session=tok-1" }),
    );

    assert.deepEqual(
      [response.status, response.headers.get("set-cookie"), received.length],
      [403, null, 0],
    );
  });
});
