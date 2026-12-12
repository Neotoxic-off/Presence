import assert from "node:assert/strict";
import { afterEach, beforeEach, describe, it, mock } from "node:test";

import {
  createToastStore,
  toast,
  toastStore,
  TOAST_DURATION_MS,
  TOAST_EXIT_MS,
  type Schedule,
} from "./toast.ts";

interface Task {
  readonly run: () => void;
  readonly delayMs: number;
  cancelled: boolean;
}

function fakeSchedule(): { schedule: Schedule; tasks: Task[] } {
  const tasks: Task[] = [];
  const schedule: Schedule = (run, delayMs) => {
    const task: Task = { run, delayMs, cancelled: false };
    tasks.push(task);
    return (): void => {
      task.cancelled = true;
    };
  };
  return { schedule, tasks };
}

function taskAt(tasks: readonly Task[], index: number): Task {
  const task = tasks[index];
  assert.ok(task, `no task scheduled at ${index}`);
  return task;
}

describe("createToastStore", () => {
  it("push adds a toast with its message and action and returns increasing ids", () => {
    const store = createToastStore(fakeSchedule().schedule);
    const undo = { label: "Undo", run: (): void => undefined };

    const first = store.push("Saved.");
    const second = store.push("Removed.", undo);

    assert.deepEqual(store.getSnapshot(), [
      { id: first, message: "Saved.", action: undefined, leaving: false },
      { id: second, message: "Removed.", action: undo, leaving: false },
    ]);
    assert.ok(second > first);
  });

  it("push schedules the auto-dismiss after the toast duration", () => {
    const { schedule, tasks } = fakeSchedule();
    const store = createToastStore(schedule);

    store.push("Saved.");

    assert.equal(taskAt(tasks, 0).delayMs, TOAST_DURATION_MS);
  });

  it("auto-dismiss marks the toast leaving, then removes it after the exit delay", () => {
    const { schedule, tasks } = fakeSchedule();
    const store = createToastStore(schedule);
    const id = store.push("Saved.");

    taskAt(tasks, 0).run();
    const leaving = store.getSnapshot();
    taskAt(tasks, 1).run();

    assert.deepEqual(leaving, [{ id, message: "Saved.", action: undefined, leaving: true }]);
    assert.equal(taskAt(tasks, 1).delayMs, TOAST_EXIT_MS);
    assert.deepEqual(store.getSnapshot(), []);
  });

  it("dismiss cancels the pending auto-dismiss", () => {
    const { schedule, tasks } = fakeSchedule();
    const store = createToastStore(schedule);
    const id = store.push("Saved.");

    store.dismiss(id);

    assert.equal(taskAt(tasks, 0).cancelled, true);
  });

  it("dismiss keeps the other toasts untouched", () => {
    const store = createToastStore(fakeSchedule().schedule);
    const first = store.push("One.");
    const second = store.push("Two.");

    store.dismiss(first);

    assert.deepEqual(
      store.getSnapshot().map((item) => [item.id, item.leaving]),
      [
        [first, true],
        [second, false],
      ],
    );
  });

  it("dismiss of an unknown or already leaving toast changes nothing", () => {
    const { schedule, tasks } = fakeSchedule();
    const store = createToastStore(schedule);
    const id = store.push("Saved.");
    store.dismiss(id);
    const before = store.getSnapshot();
    const listener = mock.fn();
    store.subscribe(listener);

    store.dismiss(id);
    store.dismiss(id + 1);

    assert.equal(store.getSnapshot(), before);
    assert.equal(listener.mock.callCount(), 0);
    assert.equal(tasks.length, 2);
  });

  it("subscribers hear every change until they unsubscribe", () => {
    const { schedule, tasks } = fakeSchedule();
    const store = createToastStore(schedule);
    const listener = mock.fn();
    const unsubscribe = store.subscribe(listener);

    const id = store.push("Saved.");
    store.dismiss(id);
    unsubscribe();
    taskAt(tasks, 1).run();

    assert.equal(listener.mock.callCount(), 2);
  });

  it("pause cancels the auto-dismiss and resume restarts it with the time left", () => {
    const { schedule, tasks } = fakeSchedule();
    const clock = { time: 0 };
    const store = createToastStore(schedule, () => clock.time);
    const id = store.push("Saved.");

    clock.time = 1500;
    store.pause(id);
    clock.time = 9000;
    store.resume(id);
    taskAt(tasks, 1).run();

    assert.equal(taskAt(tasks, 0).cancelled, true);
    assert.equal(taskAt(tasks, 1).delayMs, TOAST_DURATION_MS - 1500);
    assert.equal(store.getSnapshot()[0]?.leaving, true);
  });

  it("a second pause keeps the time left from the first one", () => {
    const { schedule, tasks } = fakeSchedule();
    const clock = { time: 0 };
    const store = createToastStore(schedule, () => clock.time);
    const id = store.push("Saved.");

    clock.time = 1000;
    store.pause(id);
    clock.time = 4000;
    store.pause(id);
    store.resume(id);

    assert.equal(taskAt(tasks, 1).delayMs, TOAST_DURATION_MS - 1000);
  });

  it("pause and resume of an unknown or running toast schedule nothing", () => {
    const { schedule, tasks } = fakeSchedule();
    const store = createToastStore(schedule, () => 0);
    const id = store.push("Saved.");

    store.resume(id);
    store.pause(id + 1);
    store.resume(id + 1);

    assert.equal(tasks.length, 1);
    assert.equal(taskAt(tasks, 0).cancelled, false);
  });

  it("a leaving toast ignores pause, and a dismissed paused toast ignores resume", () => {
    const { schedule, tasks } = fakeSchedule();
    const store = createToastStore(schedule, () => 0);
    const id = store.push("Saved.");
    store.pause(id);

    store.dismiss(id);
    store.pause(id);
    store.resume(id);

    assert.equal(tasks.length, 2);
    assert.equal(taskAt(tasks, 1).delayMs, TOAST_EXIT_MS);
    assert.equal(taskAt(tasks, 1).cancelled, false);
  });
});

describe("toast", () => {
  beforeEach(() => {
    mock.timers.enable({ apis: ["setTimeout"] });
  });

  afterEach(() => {
    mock.timers.reset();
  });

  it("shows a toast on the app store that leaves on its own after the duration", () => {
    const id = toast("Saved.");
    const shown = toastStore.getSnapshot().some((item) => item.id === id);

    mock.timers.tick(TOAST_DURATION_MS);
    mock.timers.tick(TOAST_EXIT_MS);

    assert.equal(shown, true);
    assert.equal(
      toastStore.getSnapshot().some((item) => item.id === id),
      false,
    );
  });

  it("cancels the real timer when dismissed early", () => {
    const id = toast("Saved.");

    toastStore.dismiss(id);
    mock.timers.tick(TOAST_EXIT_MS);

    assert.equal(
      toastStore.getSnapshot().some((item) => item.id === id),
      false,
    );
  });
});
