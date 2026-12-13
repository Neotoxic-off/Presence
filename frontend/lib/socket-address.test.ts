import assert from "node:assert/strict";
import { createServer, type Server } from "node:http";
import type { AddressInfo } from "node:net";
import { after, before, describe, it } from "node:test";

import { clientAddress, trustedProxies } from "./socket-address.ts";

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

describe("clientAddress", () => {
  const proxies = trustedProxies("10.0.0.5, 172.18.0.0/16 ,, fd00::/8");

  const cases: [string, string | undefined, string | undefined, string][] = [
    [
      "an untrusted peer is the client, whatever it forwards",
      "203.0.113.9",
      "6.6.6.6",
      "203.0.113.9",
    ],
    [
      "a trusted proxy's forwarded client is the client",
      "10.0.0.5",
      "198.51.100.7",
      "198.51.100.7",
    ],
    ["a proxy inside a trusted subnet counts", "::ffff:172.18.3.4", "198.51.100.7", "198.51.100.7"],
    [
      "trusted hops are skipped from the right",
      "10.0.0.5",
      "6.6.6.6, 198.51.100.7, 172.18.0.2",
      "198.51.100.7",
    ],
    [
      "a client-sent entry left of the real client is ignored",
      "10.0.0.5",
      "6.6.6.6, 198.51.100.7",
      "198.51.100.7",
    ],
    ["an IPv6 proxy in a trusted subnet counts", "fd00::1", "2001:db8::7", "2001:db8::7"],
    ["a trusted proxy that forwards nothing is the client", "10.0.0.5", undefined, "10.0.0.5"],
    ["a trusted proxy that forwards garbage is the client", "10.0.0.5", "not-an-ip", "10.0.0.5"],
    [
      "only trusted hops: the leftmost one is the client",
      "10.0.0.5",
      "172.18.0.9, 172.18.0.2",
      "172.18.0.9",
    ],
    ["no peer address at all is empty", undefined, "198.51.100.7", ""],
  ];

  for (const [name, peer, forwardedFor, expected] of cases) {
    it(name, () => {
      assert.equal(clientAddress(peer, forwardedFor, proxies), expected);
    });
  }

  it("trusts nobody by default", () => {
    assert.equal(clientAddress("10.0.0.5", "198.51.100.7", trustedProxies(undefined)), "10.0.0.5");
  });

  it("skips entries that are neither an address nor a subnet", () => {
    assert.equal(
      clientAddress(
        "10.0.0.5",
        "198.51.100.7",
        trustedProxies("proxy.local, 10.0.0.5/99, 10.0.0.5"),
      ),
      "198.51.100.7",
    );
  });
});
