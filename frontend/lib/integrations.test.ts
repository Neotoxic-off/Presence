import assert from "node:assert/strict";
import { describe, it } from "node:test";

import { INTEGRATION_KINDS, type DeliveryStatus, type IntegrationKind } from "./api.ts";
import {
  deliveryLabel,
  gridMove,
  initialValues,
  integrationAnchor,
  integrationHref,
  isFailing,
  requestOf,
  serviceOf,
  SERVICES,
} from "./integrations.ts";

describe("SERVICES", () => {
  it("lists every backend kind once, in picker order", () => {
    assert.deepEqual(
      SERVICES.map((service) => service.kind),
      [...INTEGRATION_KINDS],
    );
  });

  it("gives every field a label, a placeholder and a help line", () => {
    const fields = SERVICES.flatMap((service) => service.fields);
    assert.ok(fields.every((field) => field.label && field.placeholder && field.help));
  });
});

describe("serviceOf", () => {
  it("finds the service of a kind", () => {
    assert.equal(serviceOf("teams").label, "Microsoft Teams");
  });

  it("throws on a kind the backend does not have", () => {
    assert.throws(() => serviceOf("pigeon" as IntegrationKind), /Unknown integration kind: pigeon/);
  });
});

describe("initialValues", () => {
  it("prefills the public ntfy server", () => {
    assert.deepEqual(initialValues("ntfy"), { url: "https://ntfy.sh" });
  });

  it("prefills nothing for a service without defaults", () => {
    assert.deepEqual(initialValues("discord"), {});
  });
});

describe("requestOf", () => {
  const cases: [string, IntegrationKind, Record<string, string>, boolean, object][] = [
    [
      "keeps only the fields of the kind, trimmed",
      "telegram",
      { token: " 1:AA ", chatId: "42", url: "https://ignored.test" },
      false,
      { kind: "telegram", name: "Phone", token: "1:AA", chatId: "42" },
    ],
    [
      "leaves blank optional fields out",
      "ntfy",
      { url: "https://ntfy.sh", topic: "t", token: "   " },
      false,
      { kind: "ntfy", name: "Phone", url: "https://ntfy.sh", topic: "t" },
    ],
    [
      "asks a generic webhook to sign when chosen",
      "generic",
      { url: "https://hooks.test" },
      true,
      { kind: "generic", name: "Phone", url: "https://hooks.test", signed: true },
    ],
    [
      "never asks another kind to sign",
      "slack",
      { url: "https://hooks.slack.com/services/x" },
      true,
      { kind: "slack", name: "Phone", url: "https://hooks.slack.com/services/x" },
    ],
  ];

  for (const [name, kind, values, signed, expected] of cases) {
    it(name, () => {
      assert.deepEqual(requestOf(kind, "  Phone ", values, signed), expected);
    });
  }
});

describe("integrationHref", () => {
  it("links to the integration's row in Settings", () => {
    assert.equal(integrationHref("w1"), `/settings#${integrationAnchor("w1")}`);
  });
});

describe("isFailing", () => {
  const failed: DeliveryStatus = { ok: false, at: "2026-12-12T10:00:00Z", error: "HTTP 404" };
  const cases: [string, boolean, DeliveryStatus | null, boolean][] = [
    ["enabled and failed", true, failed, true],
    ["disabled and failed", false, failed, false],
    ["enabled and delivered", true, { ...failed, ok: true }, false],
    ["enabled and never tried", true, null, false],
  ];

  for (const [name, enabled, lastDelivery, expected] of cases) {
    it(`is ${String(expected)} when ${name}`, () => {
      assert.equal(isFailing({ enabled, lastDelivery }), expected);
    });
  }
});

describe("deliveryLabel", () => {
  const now = new Date("2026-12-12T10:05:00Z");
  const cases: [string, DeliveryStatus | null, object][] = [
    ["never delivered", null, { tone: "none", text: "No delivery yet" }],
    [
      "delivered",
      { ok: true, at: "2026-12-12T10:00:00Z", error: null },
      { tone: "ok", text: "Delivered 5 min ago" },
    ],
    [
      "failed with a reason",
      { ok: false, at: "2026-12-12T10:04:00Z", error: "HTTP 404" },
      { tone: "failed", text: "Failed 1 min ago · HTTP 404" },
    ],
    [
      "failed without a reason",
      { ok: false, at: "2026-12-12T10:05:00Z", error: null },
      { tone: "failed", text: "Failed now" },
    ],
  ];

  for (const [name, status, expected] of cases) {
    it(name, () => {
      assert.deepEqual(deliveryLabel(status, now), expected);
    });
  }
});

describe("gridMove", () => {
  // 8 tiles in 4 columns: 0 1 2 3 / 4 5 6 7
  const cases: [string, number, string, number | null][] = [
    ["right moves to the next tile", 1, "ArrowRight", 2],
    ["right stops at the last tile", 7, "ArrowRight", 7],
    ["left moves to the previous tile", 4, "ArrowLeft", 3],
    ["left stops at the first tile", 0, "ArrowLeft", 0],
    ["down moves a row down", 2, "ArrowDown", 6],
    ["down stays on the last row", 6, "ArrowDown", 6],
    ["up moves a row up", 5, "ArrowUp", 1],
    ["up stays on the first row", 1, "ArrowUp", 1],
    ["home goes to the first tile", 6, "Home", 0],
    ["end goes to the last tile", 1, "End", 7],
    ["another key does not move", 3, "Enter", null],
  ];

  for (const [name, index, key, expected] of cases) {
    it(name, () => {
      assert.equal(gridMove(index, key, 8, 4), expected);
    });
  }
});
