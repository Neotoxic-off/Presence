import assert from "node:assert/strict";
import { describe, it } from "node:test";

import { accountTransitionName } from "@/lib/view-transition";

describe("accountTransitionName", () => {
  const cases: [string, string][] = [
    ["nova_idle", "account-nova_idle"],
    ["Atlas-2", "account-Atlas-2"],
    ["a.b c", "account-a_46_b_32_c"],
    ["", "account-"],
  ];

  for (const [username, expected] of cases) {
    it(`names "${username}" ${expected}`, () => {
      assert.equal(accountTransitionName(username), expected);
    });
  }
});
