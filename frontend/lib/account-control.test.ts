import assert from "node:assert/strict";
import { describe, it } from "node:test";

import {
  ACCOUNT_REQUESTS,
  controlAccount,
  type ControlAction,
  type ControlDeps,
} from "./account-control.ts";
import { pauseAccount, resumeAccount, startAccount, stopAccount } from "./api.ts";
import type { ToastAction } from "./toast.ts";

const TARGET = { username: "nova_01", name: "Nova" };

interface Recorder {
  readonly deps: ControlDeps;
  readonly events: string[];
  readonly toasts: { message: string; action: ToastAction }[];
}

/** Every request resolves unless `failing` names it; each call and callback is recorded in order. */
function recorder(
  failing: ControlAction | null = null,
  failure: Error = new Error("busy"),
): Recorder {
  const events: string[] = [];
  const toasts: { message: string; action: ToastAction }[] = [];
  const request =
    (action: ControlAction) =>
    (username: string): Promise<void> => {
      events.push(`${action} ${username}`);
      return action === failing ? Promise.reject(failure) : Promise.resolve();
    };
  return {
    events,
    toasts,
    deps: {
      requests: {
        start: request("start"),
        stop: request("stop"),
        pause: request("pause"),
        resume: request("resume"),
      },
      notify: (message, action): void => {
        toasts.push({ message, action });
      },
      onPending: (action): void => {
        events.push(`pending ${action ?? "none"}`);
      },
      onError: (message): void => {
        events.push(`error ${message}`);
      },
    },
  };
}

describe("controlAccount", () => {
  const undoable: [ControlAction, string, ControlAction][] = [
    ["stop", "Stopped Nova.", "start"],
    ["pause", "Paused Nova.", "resume"],
  ];

  for (const [action, message, undo] of undoable) {
    it(`toasts "${message}" after ${action}, and Undo runs ${undo}`, async () => {
      const test = recorder();

      await controlAccount(action, TARGET, test.deps);
      const toast = test.toasts[0];
      assert.ok(toast);
      // The undo's request starts at once; its settling is not part of this test.
      toast.action.run();

      assert.deepEqual(
        { message: toast.message, label: toast.action.label, events: test.events },
        {
          message,
          label: "Undo",
          events: [
            `pending ${action}`,
            `${action} nova_01`,
            "pending none",
            `pending ${undo}`,
            `${undo} nova_01`,
          ],
        },
      );
    });
  }

  for (const action of ["start", "resume"] as const) {
    it(`shows no toast after ${action}`, async () => {
      const test = recorder();

      await controlAccount(action, TARGET, test.deps);

      assert.deepEqual(
        { toasts: test.toasts.length, events: test.events },
        { toasts: 0, events: [`pending ${action}`, `${action} nova_01`, "pending none"] },
      );
    });
  }

  /** Error-shaped but not an Error instance, as a value thrown across realms would be. */
  const notAnError: Error = { name: "Error", message: "boom" };
  const failures: [string, Error, string][] = [
    ["the error's message", new Error("busy"), "error busy"],
    ["a generic message for a non-Error", notAnError, "error Request failed"],
  ];

  for (const [name, failure, expected] of failures) {
    it(`reports a failed stop with ${name}, clears pending and offers no undo`, async () => {
      const test = recorder("stop", failure);

      await controlAccount("stop", TARGET, test.deps);

      assert.deepEqual(
        { toasts: test.toasts.length, events: test.events },
        { toasts: 0, events: ["pending stop", "stop nova_01", expected, "pending none"] },
      );
    });
  }

  it("sends each action to its API call", () => {
    assert.deepEqual(ACCOUNT_REQUESTS, {
      start: startAccount,
      stop: stopAccount,
      pause: pauseAccount,
      resume: resumeAccount,
    });
  });
});
