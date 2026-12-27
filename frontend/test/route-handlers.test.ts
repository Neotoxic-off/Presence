import assert from "node:assert/strict";
import type { IncomingHttpHeaders, IncomingMessage, ServerResponse } from "node:http";
import { after, beforeEach, describe, it } from "node:test";

import { NextRequest } from "next/server";

import { MAX_SIGN_IN_BODY_BYTES } from "@/lib/sign-in";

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
const bootstrapRoute = await import("../app/auth/bootstrap/route.ts");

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

  it("forwards no header of the browser as is, and the client address from the socket", async () => {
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
      { ...NO_CLIENT_HEADERS, "x-presence-client-ip": "10.0.0.7" },
    );
  });

  it("sends no X-Session-Token without a session cookie", async () => {
    await proxied(["accounts"], new NextRequest(`${SITE}/api/accounts`));

    assert.equal(onlyRequest().headers["x-session-token"], undefined);
  });

  it("forwards a bearer token as X-Api-Token, never the session cookie", async () => {
    const request = new NextRequest(`${SITE}/api/accounts`, {
      headers: { authorization: "Bearer prs_abc", cookie: "presence_session=tok-1" },
    });

    await proxied(["accounts"], request);

    const { headers } = onlyRequest();
    assert.deepEqual(
      [headers["x-api-token"], headers["x-session-token"], headers.authorization, headers.cookie],
      ["prs_abc", undefined, undefined, undefined],
    );
  });

  it("lets a bearer write without Origin reach the backend", async () => {
    const request = new NextRequest(`${SITE}/api/accounts/alice/stop`, {
      method: "POST",
      headers: { host: "localhost:1010", authorization: "Bearer prs_abc" },
    });

    const response = await apiRoute.POST(request, {
      params: Promise.resolve({ path: ["accounts", "alice", "stop"] }),
    });

    assert.deepEqual([response.status, onlyRequest().headers["x-api-token"]], [200, "prs_abc"]);
  });

  it("sends the client address as unknown when the socket gave none", async () => {
    await proxied(["accounts"], new NextRequest(`${SITE}/api/accounts`));

    assert.equal(onlyRequest().headers["x-presence-client-ip"], "unknown");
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

  it("streams the upload to the backend instead of holding it in memory", async () => {
    const chunks = [ZIP_BYTES, Buffer.alloc(64 * 1024, 1), ZIP_BYTES];
    const upload = new ReadableStream<Uint8Array>({
      start(controller): void {
        chunks.forEach((chunk) => {
          controller.enqueue(chunk);
        });
        controller.close();
      },
    });
    const request = new NextRequest(`${SITE}/api/restore`, {
      method: "POST",
      headers: { ...SAME_ORIGIN, "content-type": "application/zip" },
      body: upload,
      duplex: "half",
    });

    await proxied(["restore"], request);

    const { headers, body } = onlyRequest();
    assert.deepEqual(
      [headers["transfer-encoding"], headers["content-length"], body],
      ["chunked", undefined, Buffer.concat(chunks)],
    );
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

  // Next hands the segments over decoded once; ASP.NET routing ignores case and a trailing slash.
  for (const path of [
    ["auth", "login"],
    ["users", "bootstrap"],
    ["Auth", "Login"],
    ["USERS", "BOOTSTRAP"],
    ["auth", "login", ""],
    ["auth", "", "login"],
    ["auth/login"],
    ["auth", ".", "login"],
    ["accounts", "..", "auth", "login"],
    ["auth", "%6Cogin"],
    ["auth", "%256Cogin"],
    ["AUTH%2Flogin"],
    ["auth", "login?"],
    ["auth", "login#"],
    ["auth", "login%3F"],
    ["users", "bootstrap?"],
    ["users", "bootstrap#x"],
  ]) {
    it(`answers 404 to a POST on /api/${path.join("/")}, so no session token reaches a script`, async () => {
      const response = await apiRoute.POST(
        new NextRequest(`${SITE}/api/token-route`, {
          method: "POST",
          headers: SAME_ORIGIN,
          body: "{}",
        }),
        { params: Promise.resolve({ path }) },
      );

      assert.deepEqual([response.status, received.length], [404, 0]);
    });
  }

  // Next hands the segments over decoded: each one must reach the backend as one segment.
  const encodedTargets: [string[], string][] = [
    [["auth", "login?"], "/api/auth/login%3F"],
    [["auth", "login#"], "/api/auth/login%23"],
    [["accounts", "a/../../b"], "/api/accounts/a%2F..%2F..%2Fb"],
    [["players", "Jean Dupont", "avatar"], "/api/players/Jean%20Dupont/avatar"],
    [["players", "élodie 日本", "avatar"], "/api/players/%C3%A9lodie%20%E6%97%A5%E6%9C%AC/avatar"],
  ];

  for (const [path, url] of encodedTargets) {
    it(`forwards /api/${path.join("/")} to the backend as ${url}`, async () => {
      await proxied(path, new NextRequest(`${SITE}/api/proxied`));

      assert.equal(onlyRequest().url, url);
    });
  }

  it("still lets the page ask whether the first admin is needed", async () => {
    reply = jsonReply(200, { needed: true });

    const response = await proxied(
      ["users", "bootstrap"],
      new NextRequest(`${SITE}/api/users/bootstrap`),
    );

    assert.deepEqual([response.status, await jsonOf(response)], [200, { needed: true }]);
  });
});

function postTo(
  path: string,
  body: string,
  headers: Record<string, string> = SAME_ORIGIN,
): NextRequest {
  return new NextRequest(`${SITE}${path}`, { method: "POST", headers, body });
}

const CREDENTIALS = JSON.stringify({ username: "alice", password: "correct horse" });
const BOOTSTRAP = JSON.stringify({
  code: "ABCD-EFGH",
  username: "admin",
  password: "a long passphrase",
});

const signInRoutes: [string, (request: NextRequest) => Promise<Response>, string, string][] = [
  [
    "login route",
    (request): Promise<Response> => loginRoute.POST(request),
    "/auth/login",
    CREDENTIALS,
  ],
  [
    "bootstrap route",
    (request): Promise<Response> => bootstrapRoute.POST(request),
    "/auth/bootstrap",
    BOOTSTRAP,
  ],
];

for (const [routeName, post, path, body] of signInRoutes) {
  describe(routeName, () => {
    const signIn = (extra: Record<string, string> = {}, sent = body): Promise<Response> =>
      post(postTo(path, sent, { ...SAME_ORIGIN, ...extra }));

    it("forwards the JSON body and the last X-Forwarded-For entry, and no browser header", async () => {
      reply = jsonReply(200, { token: "tok-1" });

      await signIn({
        cookie: "other=1",
        "sec-fetch-site": "same-origin",
        "x-forwarded-for": "6.6.6.6, 10.0.0.7",
        "x-presence-client-ip": "6.6.6.6",
      });

      const [first] = received;
      assert.ok(first);
      assert.deepEqual(
        [
          first.method,
          JSON.parse(first.body.toString()) as unknown,
          first.headers["x-presence-client-ip"],
          clientHeadersSeen(first.headers),
        ],
        ["POST", JSON.parse(body) as unknown, "10.0.0.7", NO_CLIENT_HEADERS],
      );
    });

    it("forwards the browser's User-Agent, the label of the new session", async () => {
      reply = jsonReply(200, { token: "tok-1" });

      await signIn({ "user-agent": "Firefox/140 (Windows)" });

      assert.equal(received[0]?.headers["user-agent"], "Firefox/140 (Windows)");
    });

    const protocols: [string, Record<string, string>, boolean][] = [
      ["behind HTTPS", { "x-forwarded-proto": "https" }, true],
      ["behind plain HTTP", { "x-forwarded-proto": "http" }, false],
      ["without a reverse proxy", {}, false],
    ];

    for (const [name, proto, secure] of protocols) {
      it(`sets an HttpOnly, SameSite=Strict, 30-day session cookie ${name}, never the token in the body`, async () => {
        reply = jsonReply(200, { token: "tok-1", mustChangePassword: false });

        const response = await signIn(proto);

        assert.deepEqual(
          {
            status: response.status,
            body: await jsonOf(response),
            cookie: cookieAttributes(cookieNamed(response, "presence_session")),
          },
          {
            status: 200,
            body: { ok: true, mustChangePassword: false },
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

    it("tells the page when the password must change", async () => {
      reply = jsonReply(200, { token: "tok-1", mustChangePassword: true });

      const response = await signIn();

      assert.deepEqual(await jsonOf(response), { ok: true, mustChangePassword: true });
    });

    const refused: [string, Reply, number, string][] = [
      [
        "a rate-limited attempt",
        jsonReply(429, {}),
        429,
        "Too many failed attempts, try again later",
      ],
      [
        "a refusal with the backend's reason",
        jsonReply(401, { error: "wrong username or password" }),
        401,
        "wrong username or password",
      ],
      ["a refusal without a reason", jsonReply(400, {}), 400, "Sign-in failed"],
      ["a closed bootstrap", jsonReply(404, null), 404, "Sign-in failed"],
      ["an answer without a token", jsonReply(200, {}), 401, "Sign-in failed"],
      [
        "an answer whose token is not a string",
        jsonReply(200, { token: 5 }),
        401,
        "Sign-in failed",
      ],
      ["an unreachable backend", UNREACHABLE, 502, "Backend unreachable"],
    ];

    for (const [name, backendReply, status, error] of refused) {
      it(`answers ${String(status)} without a cookie to ${name}`, async () => {
        reply = backendReply;

        const response = await signIn();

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

    const malformed: [string, string][] = [
      ["a body that is not JSON", "username=alice"],
      ["a JSON null", "null"],
      ["an empty object", "{}"],
      ["a field that is not a string", body.replace('"password":"', '"password":4,"x":"')],
      ["an empty password", body.replace(/"password":"[^"]*"/, '"password":""')],
      [
        "a password over 128 characters",
        body.replace(/"password":"[^"]*"/, `"password":"${"p".repeat(129)}"`),
      ],
    ];

    for (const [name, sent] of malformed) {
      it(`answers 400 to ${name} without calling the backend`, async () => {
        const response = await signIn({}, sent);

        assert.deepEqual([response.status, received.length], [400, 0]);
      });
    }

    it("accepts a password of exactly 128 characters", async () => {
      reply = jsonReply(200, { token: "tok-1" });

      const response = await signIn(
        {},
        body.replace(/"password":"[^"]*"/, `"password":"${"p".repeat(128)}"`),
      );

      assert.equal(response.status, 200);
    });

    // The body padded with an unread field to exactly `size` bytes.
    const paddedTo = (size: number): string =>
      `{"pad":"${"x".repeat(size - body.length - 9)}",${body.slice(1)}`;
    const sizes: [string, number, number, boolean][] = [
      ["a body of exactly the limit", MAX_SIGN_IN_BODY_BYTES, 200, true],
      ["a body one byte over the limit", MAX_SIGN_IN_BODY_BYTES + 1, 413, false],
    ];

    for (const [name, size, status, reachesBackend] of sizes) {
      it(`answers ${String(status)} to ${name}`, async () => {
        reply = jsonReply(200, { token: "tok-1" });
        const sent = paddedTo(size);

        const response = await signIn({}, sent);

        assert.deepEqual(
          [Buffer.byteLength(sent), response.status, received.length > 0],
          [size, status, reachesBackend],
        );
      });
    }

    it("rejects a request from another origin with 403 before reaching the backend", async () => {
      const response = await post(postTo(path, body, FOREIGN_ORIGIN));

      assert.deepEqual([response.status, received.length], [403, 0]);
    });
  });
}

describe("sign-in setup cookie", () => {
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

    await loginRoute.POST(postTo("/auth/login", CREDENTIALS));

    const setup = received[1];
    assert.deepEqual(
      [
        received.length,
        received[0]?.url,
        setup?.method,
        setup?.url,
        setup?.headers["x-session-token"],
      ],
      [2, "/api/auth/login", "GET", "/api/setup", "tok-1"],
    );
  });

  it("marks a closed setup with a script-readable cookie that lasts as long as the session", async () => {
    reply = signInThenSetup(
      jsonReply(200, {
        disclaimerAcceptedAt: "2026-12-12T10:00:00Z",
        completedAt: "2026-12-12T10:05:00Z",
      }),
    );

    const response = await loginRoute.POST(postTo("/auth/login", CREDENTIALS));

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

      const response = await loginRoute.POST(postTo("/auth/login", CREDENTIALS));

      assert.deepEqual(
        [response.status, cookieAttributes(cookieNamed(response, "presence_setup")).expired],
        [200, true],
      );
    });
  }

  it("sends the bootstrap to the backend's first-admin route", async () => {
    reply = jsonReply(200, { token: "tok-1" });

    await bootstrapRoute.POST(postTo("/auth/bootstrap", BOOTSTRAP));

    assert.equal(received[0]?.url, "/api/users/bootstrap");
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
