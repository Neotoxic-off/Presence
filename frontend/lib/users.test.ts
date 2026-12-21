import assert from "node:assert/strict";
import { describe, it } from "node:test";

import {
  can,
  type Capability,
  canOpen,
  inviteMessage,
  isLastAdmin,
  isMe,
  isUser,
  passwordProblem,
  passwordStrength,
  ROLES,
  type Role,
  type User,
  usernameProblem,
} from "./users.ts";

function user(id: string, role: Role): User {
  return {
    id,
    username: id,
    role,
    accounts: [],
    mustChangePassword: false,
    createdAt: "2026-12-12T10:00:00Z",
    updatedAt: "2026-12-12T10:00:00Z",
    lastSignInAt: null,
    temporaryPasswordExpired: false,
  };
}

describe("can", () => {
  /** Which of Visitor, Operator, Admin may do it: the backend's role matrix. */
  const matrix: [Capability, [boolean, boolean, boolean]][] = [
    ["viewOwnAccounts", [true, true, true]],
    ["viewFleet", [false, true, true]],
    ["runAccounts", [false, true, true]],
    ["linkAccounts", [false, false, true]],
    ["deleteAccounts", [false, false, true]],
    ["revokeDevices", [false, false, true]],
    ["manageSettings", [false, false, true]],
    ["finishSetup", [false, false, true]],
    ["redeemKeys", [false, false, true]],
    ["changeLibrary", [false, false, true]],
    ["clearDiscoveryQueue", [false, false, true]],
    ["editProfile", [false, false, true]],
    ["manageApiTokens", [false, true, true]],
    ["readAudit", [false, false, true]],
    ["viewMetrics", [false, false, true]],
  ];

  for (const [capability, allowed] of matrix) {
    it(`gives ${capability} to exactly the roles the backend lets through`, () => {
      assert.deepEqual(
        ROLES.map((role) => can(role, capability)),
        allowed,
      );
    });
  }

  it("gives nothing while the role is unknown", () => {
    assert.equal(can(undefined, "viewOwnAccounts"), false);
  });
});

describe("canOpen", () => {
  const cases: [Role | undefined, string, boolean][] = [
    ["Visitor", "/", true],
    ["Visitor", "/manage", false],
    ["Visitor", "/accounts/alice", false],
    ["Operator", "/accounts/alice", true],
    ["Visitor", "/settings", false],
    ["Operator", "/settings", true],
    ["Admin", "/settings", true],
    [undefined, "/settings", false],
    ["Operator", "/admin", false],
    ["Admin", "/admin", true],
  ];

  for (const [role, path, expected] of cases) {
    it(`${expected ? "opens" : "closes"} ${path} to ${String(role)}`, () => {
      assert.equal(canOpen(role, path), expected);
    });
  }
});

describe("usernameProblem", () => {
  const cases: [string, boolean][] = [
    ["ab", false],
    ["abc", true],
    ["a".repeat(32), true],
    ["a".repeat(33), false],
    ["john.doe-2_x", true],
    ["john doe", false],
    ["jöhn", false],
    ["", false],
  ];

  for (const [username, valid] of cases) {
    it(`${valid ? "accepts" : "refuses"} '${username}'`, () => {
      assert.equal(usernameProblem(username) === null, valid);
    });
  }
});

describe("passwordProblem", () => {
  const cases: [string, string, string, string | null][] = [
    ["14 characters", "p".repeat(14), "p".repeat(14), "Use at least 15 characters"],
    ["exactly 15 characters", "p".repeat(15), "p".repeat(15), null],
    ["exactly 128 characters", "p".repeat(128), "p".repeat(128), null],
    ["129 characters", "p".repeat(129), "p".repeat(129), "Use at most 128 characters"],
    ["a different confirmation", "p".repeat(15), "q".repeat(15), "The two passwords differ"],
  ];

  for (const [name, password, confirmation, problem] of cases) {
    it(`answers ${String(problem)} to ${name}`, () => {
      assert.equal(passwordProblem(password, confirmation), problem);
    });
  }
});

describe("passwordStrength", () => {
  const cases: [number, string][] = [
    [0, "weak"],
    [14, "weak"],
    [15, "fair"],
    [19, "fair"],
    [20, "strong"],
    [128, "strong"],
    [129, "weak"],
  ];

  for (const [length, strength] of cases) {
    it(`rates ${String(length)} characters ${strength}`, () => {
      assert.equal(passwordStrength("p".repeat(length)), strength);
    });
  }
});

describe("isLastAdmin", () => {
  it("is true for the only admin", () => {
    const users = [user("a", "Admin"), user("b", "Operator")];

    assert.equal(isLastAdmin(users, users[0] ?? user("x", "Visitor")), true);
  });

  it("is false while another admin remains", () => {
    const users = [user("a", "Admin"), user("b", "Admin")];

    assert.equal(isLastAdmin(users, users[0] ?? user("x", "Visitor")), false);
  });

  it("is false for a user who is not an admin", () => {
    const users = [user("a", "Admin"), user("b", "Visitor")];

    assert.equal(isLastAdmin(users, users[1] ?? user("x", "Admin")), false);
  });
});

describe("isUser", () => {
  it("needs to know whether the temporary password expired", () => {
    const listed = user("1", "Visitor");

    assert.deepEqual(
      [isUser(listed), isUser({ ...listed, temporaryPasswordExpired: undefined })],
      [true, false],
    );
  });
});

describe("isMe", () => {
  it("refuses an unknown role", () => {
    assert.equal(
      isMe({
        id: "1",
        username: "a",
        role: "Root",
        accounts: [],
        mustChangePassword: false,
        version: "1.0.0",
      }),
      false,
    );
  });
});

describe("isUser", () => {
  for (const [lastSignInAt, valid] of [
    ["2026-12-12T10:00:00Z", true],
    [null, true],
    [undefined, false],
    [42, false],
  ] as const) {
    it(`${valid ? "accepts" : "refuses"} a last sign-in of ${String(lastSignInAt)}`, () => {
      assert.equal(isUser({ ...user("1", "Admin"), lastSignInAt }), valid);
    });
  }
});

describe("inviteMessage", () => {
  it("gives the sign-in address, the username, the temporary password and what happens next", () => {
    assert.equal(
      inviteMessage("http://192.168.1.10:3000", "bob", "abcd-efgh"),
      [
        "Your Presence sign-in:",
        "Address: http://192.168.1.10:3000/login",
        "Username: bob",
        "Temporary password: abcd-efgh",
        "You choose your own password at the first sign-in.",
      ].join("\n"),
    );
  });
});
