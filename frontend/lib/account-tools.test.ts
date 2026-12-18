import assert from "node:assert/strict";
import { afterEach, beforeEach, describe, it, mock } from "node:test";

import { ApiError, type Account } from "./api.ts";
import * as tools from "./account-tools.ts";

const sent: [string, string, string | null][] = [];

/** Answers each fetch with the next response, recording method, URL and body. */
function backendReplies(...responses: Response[]): void {
  mock.method(
    globalThis,
    "fetch",
    (input: string | URL | Request, init?: RequestInit): Promise<Response> => {
      const body = typeof init?.body === "string" ? init.body : null;
      sent.push([
        init?.method ?? "GET",
        input instanceof Request ? input.url : input.toString(),
        body,
      ]);
      const response = responses.shift();
      return response ? Promise.resolve(response) : Promise.reject(new TypeError("fetch failed"));
    },
  );
}

function json(body: unknown, status = 200): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { "Content-Type": "application/json" },
  });
}

beforeEach(() => {
  sent.length = 0;
});

afterEach(() => {
  mock.restoreAll();
});

const ITEM: tools.ChecklistItem = {
  id: "phone",
  label: "Phone number",
  status: "fix",
  detail: "None attached",
  fix: "Add a phone number on Steam.",
  helpUrl: "https://store.steampowered.com/phone/manage",
};

const CHECKLIST: tools.Checklist = {
  items: [ITEM, { ...ITEM, id: "email", status: "ok" }, { ...ITEM, id: "vac", status: "unknown" }],
  steamLevel: 12,
  credentialChanges: [{ kind: "password", at: 1_800_000_000 }],
};

const WEEK: tools.ScheduleDay[] = [
  { date: "2026-12-14", hours: { Custom: 24, Human: 4.5, Nerd: 15.2, Shared: 21 } },
  { date: "2026-12-15", hours: { Custom: 24, Human: 5.6, Nerd: 16, Shared: 22.4 } },
];

describe("schedule preview labels", () => {
  it("keeps the bare label while the week is unknown", () => {
    assert.equal(tools.profileOptionLabel("Human", [], "Human"), "Human");
  });

  for (const [profile, expected] of [
    ["Human", "Human · ~5 h/day"],
    ["Shared", "Shared · ~22 h/day"],
    ["Custom", "Custom · ~24 h/day"],
  ] as const) {
    it(`adds the week's rounded mean of ${profile}`, () => {
      assert.equal(tools.profileOptionLabel(profile, WEEK, profile), expected);
    });
  }

  it("names the weekday of a calendar date", () => {
    assert.deepEqual(["2026-12-14", "2026-12-20"].map(tools.weekdayOf), ["Mon", "Sun"]);
  });
});

describe("account tools API", () => {
  it("reads the checklist of an account, escaping its name", async () => {
    backendReplies(json(CHECKLIST));

    assert.deepEqual(await tools.getChecklist("a b"), CHECKLIST);
    assert.deepEqual(sent, [["GET", "/api/accounts/a%20b/checklist", null]]);
  });

  it("rejects a checklist whose help link is not https", async () => {
    backendReplies(json({ ...CHECKLIST, items: [{ ...ITEM, helpUrl: "javascript:alert(1)" }] }));

    await assert.rejects(tools.getChecklist("alice"), /Unexpected response shape/);
  });

  it("reads the link history", async () => {
    const history: tools.LinkEvent[] = [
      { kind: "relinked", at: 300, tokenExpiresAt: null },
      { kind: "linked", at: 100, tokenExpiresAt: 200 },
    ];
    backendReplies(json(history));

    assert.deepEqual(await tools.getLinkHistory("alice"), history);
    assert.deepEqual(sent, [["GET", "/api/accounts/alice/links", null]]);
  });

  it("reads the profile, with or without privacy", async () => {
    const privacy: tools.ProfilePrivacy = {
      profile: "public",
      inventory: "private",
      gifts: "friends",
      ownedGames: "public",
      playtime: "unknown",
      friends: "public",
    };
    backendReplies(
      json({ personaName: "Alice", privacy }),
      json({ personaName: null, privacy: null }),
    );

    assert.deepEqual(await tools.getProfile("alice"), { personaName: "Alice", privacy });
    assert.deepEqual(await tools.getProfile("alice"), { personaName: null, privacy: null });
  });

  it("rejects a profile with an unknown privacy level", async () => {
    backendReplies(json({ personaName: "Alice", privacy: { profile: "everyone" } }));

    await assert.rejects(tools.getProfile("alice"), /Unexpected response shape/);
  });

  it("reads the schedule preview in the browser's time zone", async (t) => {
    const original = process.env["TZ"];
    t.after(() => {
      if (original === undefined) delete process.env["TZ"];
      else process.env["TZ"] = original;
    });
    process.env["TZ"] = "Asia/Tokyo";
    backendReplies(json(WEEK));

    assert.deepEqual(await tools.getSchedulePreview("alice"), WEEK);
    assert.deepEqual(sent, [
      ["GET", "/api/accounts/alice/schedule-preview?timeZone=Asia%2FTokyo", null],
    ]);
  });

  it("rejects a schedule preview missing a profile", async () => {
    backendReplies(json([{ date: "2026-12-14", hours: { Custom: 24, Human: 5 } }]));

    await assert.rejects(tools.getSchedulePreview("alice"), /Unexpected response shape/);
  });

  it("renames the profile with a PUT of the name", async () => {
    backendReplies(json({ personaName: "Alice" }, 202));

    await tools.renamePersona("alice", "Alice");

    assert.deepEqual(sent, [["PUT", "/api/accounts/alice/profile/name", '{"name":"Alice"}']]);
  });

  it("surfaces the backend's rate-limit message on a rename", async () => {
    backendReplies(json({ error: "at most 3 profile edits every 10 minutes" }, 429));

    await assert.rejects(
      tools.renamePersona("alice", "Alice"),
      (error: unknown) =>
        error instanceof ApiError && error.message === "at most 3 profile edits every 10 minutes",
    );
  });
});

describe("personaNameError", () => {
  const cases: [string, string, string | null, string | null][] = [
    ["accepts a new name", "  Alice  ", "Bob", null],
    ["refuses a blank name", "   ", "Bob", "Enter a name"],
    ["accepts 32 emoji as 32 characters", "🎮".repeat(32), null, null],
    ["refuses 33 characters", "a".repeat(33), null, "At most 32 characters"],
    ["refuses a control character", "bad\u0007bell", null, "No control characters"],
    ["refuses the current name", " Alice ", "Alice", "That is already the name"],
  ];
  for (const [name, input, current, expected] of cases) {
    it(name, () => {
      assert.equal(tools.personaNameError(input, current), expected);
    });
  }
});

describe("checklistBadge", () => {
  it("is null when nothing needs a fix", () => {
    assert.equal(tools.checklistBadge({ checklistToFix: [] }), null);
  });

  it("counts and lists the checks to fix", () => {
    assert.deepEqual(
      tools.checklistBadge({ checklistToFix: ["Phone number: None attached", "Family View: On"] }),
      {
        label: "2 to fix",
        title: "Account checks to fix: Phone number: None attached · Family View: On",
      },
    );
  });
});

describe("relinkReason", () => {
  const cases: [Pick<Account, "tokenState">, string | null][] = [
    [{ tokenState: "ok" }, null],
    [{ tokenState: "expiring" }, "Its sign-in expires soon"],
    [{ tokenState: "expired" }, "Its sign-in expired"],
    [{ tokenState: "missing" }, "Steam refused its sign-in, or none is stored"],
  ];
  for (const [input, expected] of cases) {
    it(`${input.tokenState} → ${String(expected)}`, () => {
      assert.equal(tools.relinkReason(input), expected);
    });
  }
});

describe("labels", () => {
  it("names each credential change", () => {
    assert.deepEqual(
      (["password", "email", "reset"] as const).map((kind) =>
        tools.credentialChangeLabel({ kind, at: 0 }),
      ),
      ["Password changed", "Email changed", "Password reset"],
    );
  });

  it("names link events", () => {
    assert.equal(tools.linkEventLabel({ kind: "linked", at: 0, tokenExpiresAt: null }), "Linked");
    assert.equal(
      tools.linkEventLabel({ kind: "relinked", at: 0, tokenExpiresAt: null }),
      "Re-linked",
    );
  });

  it("sums up the checklist, with the checks to fix when there are some", () => {
    assert.equal(tools.checklistSummary(CHECKLIST.items), "1 of 3 ok · 1 to fix");
    assert.equal(tools.checklistSummary([{ ...ITEM, status: "ok" }]), "1 of 1 ok");
    assert.equal(
      tools.checklistSummary([{ ...ITEM, status: "unknown" }]),
      "Not read yet: the checks run when the account logs on",
    );
  });

  it("turns Unix seconds into an ISO date", () => {
    assert.equal(tools.isoOf(1_800_000_000), "2027-01-15T08:00:00.000Z");
  });
});

describe("tokenExpiryText", () => {
  const now = Date.UTC(2026, 11, 12);
  it("says when a still valid sign-in expires", () => {
    assert.equal(
      tools.tokenExpiryText(Date.UTC(2027, 5, 29, 12) / 1000, now),
      "sign-in expires in 7 mo",
    );
  });
  it("says when a sign-in expired", () => {
    assert.equal(
      tools.tokenExpiryText(Date.UTC(2026, 5, 16, 12) / 1000, now),
      "sign-in expired 6 mo ago",
    );
  });
});

describe("goalEta", () => {
  const WEEK = [2, 2, 2, 2, 2, 2, 2];
  const cases: [string, number, number[], string | null][] = [
    ["is today when today's hours cover it", 120, WEEK, "done today"],
    ["is tomorrow one minute past today", 121, WEEK, "done tomorrow"],
    ["counts days within the week", 7 * 60, WEEK, "done in ~3 d"],
    ["goes past the week at its mean", 16 * 60, WEEK, "done in ~7 d"],
    ["skips days without play", 60, [0, 0, 1], "done in ~2 d"],
    ["is unknown when the week holds no play", 60, [0, 0, 0], null],
    ["is unknown before the week loads", 60, [], null],
  ];

  for (const [name, remaining, hours, expected] of cases) {
    it(name, () => {
      assert.equal(tools.goalEta(remaining, hours), expected);
    });
  }
});

describe("refundNote", () => {
  const NOW = new Date("2026-12-18T12:00:00Z");
  const cases: [string, string | undefined, string | null][] = [
    [
      "warns inside the window",
      "2026-12-24T18:00:00Z",
      "Refundable until Dec 24 if played under 2 h: idling it past 2 h ends the refund.",
    ],
    ["says nothing once the window closed", "2026-12-18T12:00:00Z", null],
    ["says nothing for a game not bought lately", undefined, null],
  ];

  for (const [name, until, expected] of cases) {
    it(name, () => {
      assert.equal(tools.refundNote(until, NOW), expected);
    });
  }
});
