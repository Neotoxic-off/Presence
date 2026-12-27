import assert from "node:assert/strict";
import { afterEach, beforeEach, describe, it, mock } from "node:test";

import * as push from "./push.ts";

const READY: push.PushEnvironment = {
  isSecureContext: true,
  hasServiceWorker: true,
  hasPushManager: true,
  permission: "default",
  userAgent: "Mozilla/5.0 (Linux; Android 15) Chrome/140.0",
  maxTouchPoints: 5,
  standalone: false,
};

const IPHONE = "Mozilla/5.0 (iPhone; CPU iPhone OS 18_0 like Mac OS X) Safari/604.1";
const IPAD = "Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) Safari/605.1.15";

const DEVICE: push.PushDevice = {
  id: "abc",
  service: "fcm.googleapis.com",
  createdAt: "2026-12-13T10:00:00Z",
  preset: "important",
};

describe("pushSupport", () => {
  const cases: [string, Partial<push.PushEnvironment>, push.PushSupport][] = [
    ["is ready in a secure context with push", {}, "ready"],
    ["refuses plain http", { isSecureContext: false }, "insecure"],
    ["says http first, even on iOS", { isSecureContext: false, userAgent: IPHONE }, "insecure"],
    [
      "asks an iPhone tab to install first",
      { userAgent: IPHONE, hasPushManager: false },
      "install-ios",
    ],
    [
      "asks an iPad tab to install first",
      { userAgent: IPAD, hasPushManager: false },
      "install-ios",
    ],
    ["is ready in the home screen app", { userAgent: IPHONE, standalone: true }, "ready"],
    ["reads a touchless Mac as a desktop", { userAgent: IPAD, maxTouchPoints: 0 }, "ready"],
    ["needs a service worker", { hasServiceWorker: false }, "unsupported"],
    ["needs the push manager", { hasPushManager: false }, "unsupported"],
    ["says when the site is blocked", { permission: "denied" }, "blocked"],
  ];

  for (const [name, overrides, expected] of cases) {
    it(name, () => {
      assert.equal(push.pushSupport({ ...READY, ...overrides }), expected);
    });
  }
});

describe("pushStep", () => {
  const cases: [push.PushSupport, boolean, boolean, push.PushStep | null][] = [
    ["install-ios", false, false, "install"],
    ["ready", false, false, "enable"],
    ["ready", true, false, "test"],
    ["ready", true, true, "done"],
    ["insecure", false, false, null],
    ["unsupported", false, false, null],
    ["blocked", false, false, null],
  ];

  for (const [support, subscribed, tested, expected] of cases) {
    it(`${support}, subscribed ${String(subscribed)}, tested ${String(tested)}: ${String(expected)}`, () => {
      assert.equal(push.pushStep(support, subscribed, tested), expected);
    });
  }
});

describe("serviceLabel", () => {
  const cases: [string, string][] = [
    ["fcm.googleapis.com", "Chrome or Android"],
    ["updates.push.services.mozilla.com", "Firefox"],
    ["wns2-par02p.notify.windows.com", "Edge or Windows"],
    ["web.push.apple.com", "Safari or iPhone"],
    ["push.example.net", "push.example.net"],
  ];

  for (const [host, label] of cases) {
    it(`names ${host}`, () => {
      assert.equal(push.serviceLabel(host), label);
    });
  }
});

describe("base64UrlToBytes", () => {
  it("decodes url-safe base64 without padding", () => {
    assert.deepEqual([...push.base64UrlToBytes("-_8")], [0xfb, 0xff]);
  });

  it("decodes a padded length", () => {
    assert.deepEqual([...push.base64UrlToBytes("AAEC")], [0, 1, 2]);
  });
});

describe("upsertDevice", () => {
  it("replaces the device of the same id", () => {
    const changed: push.PushDevice = { ...DEVICE, preset: "off" };

    assert.deepEqual(push.upsertDevice([DEVICE], changed), [changed]);
  });

  it("adds a new device at the end", () => {
    const other: push.PushDevice = { ...DEVICE, id: "def" };

    assert.deepEqual(push.upsertDevice([DEVICE], other), [DEVICE, other]);
  });
});

describe("isPushPreset", () => {
  it("accepts the three presets only", () => {
    assert.deepEqual(["important", "everything", "off", "loud"].map(push.isPushPreset), [
      true,
      true,
      true,
      false,
    ]);
  });
});

interface SentRequest {
  method: string;
  url: string;
  body: BodyInit | null | undefined;
}

let sent: SentRequest[] = [];

function backendReplies(...responses: Response[]): void {
  mock.method(
    globalThis,
    "fetch",
    (input: string | URL | Request, init?: RequestInit): Promise<Response> => {
      sent.push({
        method: init?.method ?? "GET",
        url: input instanceof Request ? input.url : input.toString(),
        body: init?.body,
      });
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

describe("push API", () => {
  beforeEach(() => {
    sent = [];
  });

  afterEach(() => {
    mock.restoreAll();
  });

  it("reads the public key", async () => {
    backendReplies(json({ publicKey: "BPub" }));

    assert.equal(await push.getPushKey(), "BPub");
    assert.equal(sent[0]?.url, "/api/push/key");
  });

  it("lists the own devices", async () => {
    backendReplies(json([DEVICE]));

    assert.deepEqual(await push.listPushDevices(), [DEVICE]);
  });

  it("sends the browser subscription as is", async () => {
    const subscription: PushSubscriptionJSON = {
      endpoint: "https://fcm.googleapis.com/fcm/send/x",
      keys: { p256dh: "key", auth: "secret" },
    };
    backendReplies(json(DEVICE));

    assert.deepEqual(await push.addPushDevice(subscription), DEVICE);
    assert.deepEqual(sent[0], {
      method: "POST",
      url: "/api/push/subscriptions",
      body: JSON.stringify(subscription),
    });
  });

  it("ties this browser's device to the current session by its endpoint", async () => {
    backendReplies(new Response(null, { status: 204 }));

    await push.rebindDevice({ endpoint: "https://fcm.googleapis.com/fcm/send/x" });
    assert.deepEqual(sent[0], {
      method: "POST",
      url: "/api/push/rebind",
      body: JSON.stringify({ endpoint: "https://fcm.googleapis.com/fcm/send/x" }),
    });
  });

  it("rebinds nothing for a browser without a subscription", async () => {
    backendReplies();

    await push.rebindDevice(null);
    assert.equal(sent.length, 0);
  });

  it("takes a device the server does not have as nothing to rebind", async () => {
    backendReplies(json({}, 404));

    await push.rebindDevice({ endpoint: "https://fcm.googleapis.com/fcm/send/x" });
    assert.equal(sent.length, 1);
  });

  it("surfaces a failed rebind", async () => {
    backendReplies(json({ error: "could not save" }, 500));

    await assert.rejects(push.rebindDevice({ endpoint: "https://fcm.googleapis.com/fcm/send/x" }), {
      message: "could not save",
    });
  });

  it("changes a preset", async () => {
    backendReplies(json({ ...DEVICE, preset: "off" }));

    assert.equal((await push.setPushPreset("a/b", "off")).preset, "off");
    assert.deepEqual(sent[0], {
      method: "PUT",
      url: "/api/push/subscriptions/a%2Fb",
      body: JSON.stringify({ preset: "off" }),
    });
  });

  it("removes a device", async () => {
    backendReplies(new Response(null, { status: 204 }));

    await push.removePushDevice("abc");
    assert.deepEqual(sent[0], {
      method: "DELETE",
      url: "/api/push/subscriptions/abc",
      body: undefined,
    });
  });

  it("sends a test and surfaces the backend's reason", async () => {
    backendReplies(json({ error: "the push service did not take the test: try again later" }, 502));

    await assert.rejects(push.testPushDevice("abc"), {
      message: "the push service did not take the test: try again later",
    });
    assert.deepEqual(sent[0]?.body, JSON.stringify({ id: "abc" }));
  });

  it("rejects a device of an unknown preset", async () => {
    backendReplies(json([{ ...DEVICE, preset: "loud" }]));

    await assert.rejects(push.listPushDevices(), /Unexpected response shape/);
  });
});

describe("keyMatches", () => {
  it("is true for the key the browser subscribed with", () => {
    assert.equal(push.keyMatches(push.base64UrlToBytes("AAEC").buffer, "AAEC"), true);
  });

  it("is false after the server made new keys", () => {
    assert.equal(push.keyMatches(push.base64UrlToBytes("AAED").buffer, "AAEC"), false);
  });

  it("is false for a different length or no key", () => {
    assert.deepEqual(
      [
        push.keyMatches(push.base64UrlToBytes("AAECAw").buffer, "AAEC"),
        push.keyMatches(null, "AAEC"),
      ],
      [false, false],
    );
  });
});

describe("currentSubscription", () => {
  it("is null where there is no service worker", async () => {
    assert.equal(await push.currentSubscription(), null);
  });
});

describe("forgetDevice", () => {
  const SUBSCRIPTION_JSON: PushSubscriptionJSON = {
    endpoint: "https://fcm.googleapis.com/fcm/send/x",
    keys: { p256dh: "key", auth: "secret" },
  };

  function browserSubscription(unsubscribed: string[]): push.ForgettableSubscription {
    return {
      toJSON: (): PushSubscriptionJSON => SUBSCRIPTION_JSON,
      unsubscribe: (): Promise<boolean> => {
        unsubscribed.push("yes");
        return Promise.resolve(true);
      },
    };
  }

  beforeEach(() => {
    sent = [];
  });

  afterEach(() => {
    mock.restoreAll();
  });

  it("removes the device on the server, then unsubscribes the browser", async () => {
    const unsubscribed: string[] = [];
    backendReplies(json(DEVICE), new Response(null, { status: 204 }));

    await push.forgetDevice(browserSubscription(unsubscribed));

    assert.deepEqual(
      sent.map((request) => `${request.method} ${request.url}`),
      ["POST /api/push/subscriptions", "DELETE /api/push/subscriptions/abc"],
    );
    assert.deepEqual(unsubscribed, ["yes"]);
  });

  it("still unsubscribes the browser when the server cannot be reached", async () => {
    const unsubscribed: string[] = [];
    backendReplies();

    await push.forgetDevice(browserSubscription(unsubscribed));

    assert.deepEqual(unsubscribed, ["yes"]);
  });

  it("does nothing without a subscription", async () => {
    backendReplies();

    await push.forgetDevice(null);

    assert.deepEqual(sent, []);
  });
});
