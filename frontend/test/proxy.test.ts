import assert from "node:assert/strict";
import { describe, it } from "node:test";

import { NextRequest } from "next/server";

import { config, proxy } from "../proxy.ts";

const SITE = "http://localhost:1010";
const SESSION = "presence_session=tok-1";
const SET_UP = `${SESSION}; presence_setup=done`;

function visit(path: string, cookie: string | null): Response {
  const headers: Record<string, string> = cookie === null ? {} : { cookie };
  return proxy(new NextRequest(`${SITE}${path}`, { headers }));
}

describe("page proxy", () => {
  const redirects: [string, string, string | null, string][] = [
    ["sends a visitor without a session to the login page", "/manage", null, `${SITE}/login`],
    ["sends a visitor with a session away from the login page", "/login", SESSION, `${SITE}/`],
    ["sends a visitor whose setup is not done to the wizard", "/", SESSION, `${SITE}/setup`],
    [
      "sends a deep link past the wizard back to it",
      "/settings",
      `${SESSION}; presence_setup=pending`,
      `${SITE}/setup`,
    ],
    ["sends a visitor whose setup is done away from the wizard", "/setup", SET_UP, `${SITE}/`],
  ];

  for (const [name, path, cookie, location] of redirects) {
    it(name, () => {
      const response = visit(path, cookie);

      assert.deepEqual([response.status, response.headers.get("location")], [307, location]);
    });
  }

  const passes: [string, string, string | null][] = [
    ["lets a visitor with a session and a done setup reach a page", "/manage", SET_UP],
    ["lets a visitor whose setup is not done reach the wizard", "/setup", SESSION],
    ["lets a visitor without a session reach the login page", "/login", null],
    // Its first step creates the first admin; the page sends to /login once one exists.
    ["lets a visitor without a session reach the wizard", "/setup", null],
  ];

  for (const [name, path, cookie] of passes) {
    it(name, () => {
      const response = visit(path, cookie);

      assert.deepEqual(
        [response.headers.get("x-middleware-next"), response.headers.get("location")],
        ["1", null],
      );
    });
  }
});

describe("page proxy matcher", () => {
  const [pattern] = config.matcher;
  const matcher = new RegExp(`^${pattern ?? ""}$`);

  const cases: [string, boolean][] = [
    ["/", true],
    ["/manage", true],
    ["/accounts/alice", true],
    ["/login", true],
    ["/setup", true],
    ["/api/accounts", false],
    ["/auth/login", false],
    ["/_next/static/chunk.js", false],
    ["/favicon.ico", false],
    ["/icon.png", false],
    ["/apple-icon.png", false],
    ["/icon-192.png", false],
    ["/icon-512.png", false],
    ["/icon-maskable.png", false],
    ["/manifest.webmanifest", false],
    ["/sw.js", false],
  ];

  for (const [path, matched] of cases) {
    it(`${matched ? "runs" : "does not run"} on ${path}`, () => {
      assert.equal(matcher.test(path), matched);
    });
  }
});
