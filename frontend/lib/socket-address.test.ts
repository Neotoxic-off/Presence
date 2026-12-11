import assert from "node:assert/strict";
import { createServer, type Server } from "node:http";
import type { AddressInfo } from "node:net";
import { after, before, describe, it } from "node:test";

import "./socket-address.ts";

describe("socket-address preload", () => {
  let server: Server;
  let url: string;

  before(async () => {
    server = createServer((request, response) => {
      response.end(request.headers["x-forwarded-for"] ?? "");
    });
    await new Promise<void>((resolve) => server.listen(0, "127.0.0.1", resolve));
    url = `http://127.0.0.1:${(server.address() as AddressInfo).port}/`;
  });

  after(() => {
    server.close();
  });

  const cases: [string, Record<string, string>][] = [
    [
      "replaces a client-sent X-Forwarded-For with the peer address",
      { "x-forwarded-for": "6.6.6.6" },
    ],
    ["fills X-Forwarded-For with the peer address when the client sent none", {}],
  ];

  for (const [name, headers] of cases) {
    it(name, async () => {
      const response = await fetch(url, { headers });

      assert.equal(await response.text(), "127.0.0.1");
    });
  }
});
