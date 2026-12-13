import assert from "node:assert/strict";
import { describe, it } from "node:test";

import {
  canContinue,
  INDICATOR_STEPS,
  isSetupStep,
  nextStep,
  owesOnlyDisclaimer,
  previousStep,
  resolveStep,
  type SetupState,
  type SetupStep,
  setupDoneCookie,
  setupScreen,
  stepDirection,
  stepUrl,
} from "./setup.ts";
import type { Role } from "./users.ts";

const FRESH: SetupState = { disclaimerAcceptedAt: null, completedAt: null };
const ACCEPTED: SetupState = { disclaimerAcceptedAt: "2026-12-12T10:00:00Z", completedAt: null };
const COMPLETED: SetupState = {
  disclaimerAcceptedAt: "2026-12-12T10:00:00Z",
  completedAt: "2026-12-12T10:05:00Z",
};

describe("resolveStep", () => {
  const cases: [string, string | null, SetupState, number, SetupStep][] = [
    ["starts a fresh instance on the welcome step", null, FRESH, 0, "welcome"],
    ["never lets a deep link skip the disclaimer", "preferences", FRESH, 0, "welcome"],
    ["asks for the first account once the disclaimer is accepted", null, ACCEPTED, 0, "link"],
    ["never lets a deep link skip the first account", "notify", ACCEPTED, 0, "link"],
    ["lets a refresh go back to the disclaimer", "welcome", ACCEPTED, 0, "welcome"],
    ["resumes on notifications once an account exists", null, ACCEPTED, 1, "notify"],
    ["keeps a refresh on the preferences", "preferences", ACCEPTED, 2, "preferences"],
    ["keeps a refresh on the linked account", "link", ACCEPTED, 1, "link"],
    ["ignores an unknown step", "nope", ACCEPTED, 1, "notify"],
    ["never reopens the admin step once a user exists", "admin", ACCEPTED, 1, "notify"],
    [
      "never shows the done screen before the backend closed the setup",
      "done",
      ACCEPTED,
      1,
      "notify",
    ],
    [
      "ends on done once the setup is closed, whatever the URL says",
      "welcome",
      COMPLETED,
      1,
      "done",
    ],
  ];

  for (const [name, requested, state, accounts, expected] of cases) {
    it(name, () => {
      assert.equal(resolveStep(requested, state, accounts), expected);
    });
  }
});

describe("owesOnlyDisclaimer", () => {
  const cases: [string, SetupState, number, boolean][] = [
    ["an instance with accounts from before the wizard", FRESH, 2, true],
    ["a fresh instance", FRESH, 0, false],
    ["a wizard past the disclaimer that just linked its account", ACCEPTED, 1, false],
  ];

  for (const [name, state, accounts, expected] of cases) {
    it(`is ${String(expected)} for ${name}`, () => {
      assert.equal(owesOnlyDisclaimer(state, accounts), expected);
    });
  }
});

describe("setupScreen", () => {
  const cases: [string, Role, SetupState, "closed" | "pending" | "wizard"][] = [
    ["opens the wizard to an admin", "Admin", ACCEPTED, "wizard"],
    ["makes an operator wait for an admin", "Operator", FRESH, "pending"],
    ["makes a visitor wait for an admin", "Visitor", ACCEPTED, "pending"],
    ["sends a visitor to the dashboard once the setup is closed", "Visitor", COMPLETED, "closed"],
    ["sends an admin to the dashboard once the setup is closed", "Admin", COMPLETED, "closed"],
  ];

  for (const [name, role, state, expected] of cases) {
    it(name, () => {
      assert.equal(setupScreen(role, state), expected);
    });
  }
});

describe("canContinue", () => {
  const cases: [SetupStep, boolean, number, boolean][] = [
    ["welcome", false, 3, false],
    ["welcome", true, 0, true],
    ["admin", true, 1, false],
    ["link", true, 0, false],
    ["link", false, 1, true],
    ["notify", false, 0, true],
    ["preferences", false, 0, true],
  ];

  for (const [step, understood, accountCount, expected] of cases) {
    it(`${expected ? "lets" : "keeps"} ${step} with understood=${String(understood)} and ${accountCount} account(s)`, () => {
      assert.equal(canContinue(step, { understood, accountCount }), expected);
    });
  }
});

describe("step order", () => {
  it("lists every step but done in the indicator", () => {
    assert.deepEqual(INDICATOR_STEPS, ["admin", "welcome", "link", "notify", "preferences"]);
  });

  it("moves forward and stops at the end", () => {
    assert.deepEqual(
      [nextStep("welcome"), nextStep("preferences"), nextStep("done")],
      ["link", "done", "done"],
    );
  });

  it("moves back and has nothing before the welcome step", () => {
    assert.deepEqual(
      [previousStep("notify"), previousStep("welcome"), previousStep("admin")],
      ["link", null, null],
    );
  });

  it("slides forward to a later step and back to an earlier one", () => {
    assert.deepEqual(
      [stepDirection("welcome", "link"), stepDirection("preferences", "notify")],
      ["step-forward", "step-back"],
    );
  });

  it("recognizes only the wizard's steps", () => {
    assert.deepEqual(
      [isSetupStep("notify"), isSetupStep("Notify"), isSetupStep(null)],
      [true, false, false],
    );
  });

  it("keeps the bare path for the welcome step and a query for the others", () => {
    assert.deepEqual(
      [stepUrl("admin"), stepUrl("welcome"), stepUrl("notify")],
      ["/setup", "/setup", "/setup?step=notify"],
    );
  });
});

describe("setupDoneCookie", () => {
  it("lasts as long as a session and is Secure only over HTTPS", () => {
    assert.deepEqual(
      [setupDoneCookie(false), setupDoneCookie(true)],
      [
        "presence_setup=done; Path=/; Max-Age=2592000; SameSite=Strict",
        "presence_setup=done; Path=/; Max-Age=2592000; SameSite=Strict; Secure",
      ],
    );
  });
});
