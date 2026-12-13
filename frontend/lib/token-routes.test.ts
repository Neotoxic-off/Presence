import assert from "node:assert/strict";
import { describe, it } from "node:test";

import { isTokenRoute, routeOf } from "./token-routes.ts";

describe("routeOf", () => {
  const cases: [string[], string][] = [
    [["Auth", "Login"], "auth/login"],
    [["auth", "", "login", ""], "auth/login"],
    [["auth%2Flogin"], "auth/login"],
    [["auth%252Flogin"], "auth/login"],
    [["auth\\login"], "auth/login"],
    [["a", ".", "b", "..", "..", "..", "c"], "c"],
    [["%E0%A4%A"], "%e0%a4%a"],
    [["%25252525252541"], "%2541"],
    [["auth", "login?"], "auth/login"],
    [["auth", "login%3F"], "auth/login"],
    [["auth", "login%3fx=1"], "auth/login"],
    [["auth", "login#"], "auth/login"],
    [["auth", "login%23"], "auth/login"],
    [["users", "bootstrap?", "x"], "users/bootstrap"],
  ];

  for (const [path, expected] of cases) {
    it(`reads ${JSON.stringify(path)} as ${expected}`, () => {
      assert.equal(routeOf(path), expected);
    });
  }
});

describe("isTokenRoute", () => {
  it("matches the sign-in and the first-admin routes only", () => {
    assert.deepEqual(
      [["auth", "login"], ["USERS", "Bootstrap"], ["auth", "logout"], ["users"]].map(isTokenRoute),
      [true, true, false, false],
    );
  });
});
