import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { describe, it } from "node:test";
import { runInNewContext } from "node:vm";

type Listener = (event: FakeEvent) => void;

interface FakeEvent {
  data?: { json: () => unknown } | null;
  notification?: { data?: { url?: string }; close: () => void };
  waitUntil: (work: Promise<unknown>) => void;
}

interface Shown {
  title: string;
  options: { body: string; icon: string; data: { url: string } };
}

interface FakeWindow {
  url: string;
  focus: () => Promise<void>;
}

const ORIGIN = "https://presence.example";

/** Runs public/sw.js against a fake service worker scope and returns what it did. */
function serviceWorker(openWindows: string[] = []): {
  dispatch: (type: string, event: Omit<FakeEvent, "waitUntil">) => Promise<void>;
  shown: Shown[];
  opened: string[];
  focused: string[];
} {
  const listeners = new Map<string, Listener>();
  const shown: Shown[] = [];
  const opened: string[] = [];
  const focused: string[] = [];
  const windows: FakeWindow[] = openWindows.map((url) => ({
    url,
    focus: (): Promise<void> => {
      focused.push(url);
      return Promise.resolve();
    },
  }));
  const self = {
    location: { origin: ORIGIN },
    addEventListener: (type: string, listener: Listener): void => {
      listeners.set(type, listener);
    },
    registration: {
      showNotification: (title: string, options: Shown["options"]): Promise<void> => {
        // Copied into this realm: deepEqual compares prototypes, and the script runs in its own context.
        shown.push({ title, options: structuredClone(options) });
        return Promise.resolve();
      },
    },
    clients: {
      matchAll: (): Promise<FakeWindow[]> => Promise.resolve(windows),
      openWindow: (url: string): Promise<null> => {
        opened.push(url);
        return Promise.resolve(null);
      },
    },
  };
  runInNewContext(readFileSync(new URL("../public/sw.js", import.meta.url), "utf8"), { self, URL });

  return {
    shown,
    opened,
    focused,
    dispatch: async (type, event): Promise<void> => {
      const pending: Promise<unknown>[] = [];
      listeners.get(type)?.({ ...event, waitUntil: (work) => pending.push(work) });
      await Promise.all(pending);
    },
  };
}

function pushOf(message: unknown): Omit<FakeEvent, "waitUntil"> {
  return { data: { json: (): unknown => message } };
}

function clickOn(url: string | undefined): Omit<FakeEvent, "waitUntil"> {
  return { notification: { data: url === undefined ? {} : { url }, close: (): void => undefined } };
}

describe("service worker push", () => {
  it("shows the title and account with the app icon", async () => {
    const worker = serviceWorker();

    await worker.dispatch(
      "push",
      pushOf({ title: "Logged off", body: "alice", url: "/accounts/alice" }),
    );

    assert.deepEqual(worker.shown, [
      {
        title: "Logged off",
        options: { body: "alice", icon: "/icon-192.png", data: { url: "/accounts/alice" } },
      },
    ]);
  });

  it("still shows something for an empty push", async () => {
    const worker = serviceWorker();

    await worker.dispatch("push", { data: null });

    assert.deepEqual(worker.shown, [
      { title: "Presence", options: { body: "", icon: "/icon-192.png", data: { url: "/" } } },
    ]);
  });
});

describe("service worker tap", () => {
  it("opens the account page", async () => {
    const worker = serviceWorker();

    await worker.dispatch("notificationclick", clickOn("/accounts/alice"));

    assert.deepEqual(worker.opened, [`${ORIGIN}/accounts/alice`]);
  });

  it("focuses the page when it is already open", async () => {
    const worker = serviceWorker([`${ORIGIN}/accounts/alice`]);

    await worker.dispatch("notificationclick", clickOn("/accounts/alice"));

    assert.deepEqual([worker.focused, worker.opened], [[`${ORIGIN}/accounts/alice`], []]);
  });

  it("never leaves the app's origin", async () => {
    const worker = serviceWorker();

    await worker.dispatch("notificationclick", clickOn("https://evil.example/phish"));

    assert.deepEqual(worker.opened, [`${ORIGIN}/`]);
  });

  it("opens the dashboard without a url", async () => {
    const worker = serviceWorker();

    await worker.dispatch("notificationclick", clickOn(undefined));

    assert.deepEqual(worker.opened, [`${ORIGIN}/`]);
  });
});
