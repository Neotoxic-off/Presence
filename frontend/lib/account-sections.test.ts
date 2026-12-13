import assert from "node:assert/strict";
import { describe, it } from "node:test";

import { ACCOUNT_SECTIONS, sectionFromQuery } from "./account-sections.ts";

describe("sectionFromQuery", () => {
  for (const section of ACCOUNT_SECTIONS) {
    it(`opens ${section} for ?tab=${section}`, () => {
      assert.equal(sectionFromQuery(section), section);
    });
  }

  const renamed = [
    ["session", "health"],
    ["steam", "profile"],
    ["account", "security"],
  ] as const;
  for (const [old, section] of renamed) {
    it(`maps the old ${old} tab to ${section}`, () => {
      assert.equal(sectionFromQuery(old), section);
    });
  }

  const fallbacks = [
    ["a missing tab", null],
    ["an empty tab", ""],
    ["an unknown tab", "inventory"],
    ["a differently cased tab", "Health"],
    ["an Object prototype key", "constructor"],
  ] as const;
  for (const [name, value] of fallbacks) {
    it(`opens the overview for ${name}`, () => {
      assert.equal(sectionFromQuery(value), "overview");
    });
  }
});
