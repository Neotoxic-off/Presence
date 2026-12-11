import assert from "node:assert/strict";
import type { ServerResponse } from "node:http";
import { afterEach, beforeEach, describe, it, mock } from "node:test";

import { startServer } from "../test/local-server.ts";
import {
  ACCOUNTS_STREAM_URL,
  accountsFromMessage,
  CONNECTION_LOST_MESSAGE,
  type OpenStream,
  openEventSource,
  RETRY_DELAY_MS,
  subscribeToAccounts,
  UNEXPECTED_PAYLOAD_MESSAGE,
} from "./accounts-stream.ts";
import type { Account } from "./api.ts";
import { DEMO_USERNAME, demoAccount } from "./demo.ts";

const ACCOUNT: Account = { ...demoAccount(), username: "alice" };
const PUSH = JSON.stringify([ACCOUNT]);

describe("accountsFromMessage", () => {
  it("returns the pushed accounts", () => {
    assert.deepEqual(accountsFromMessage(PUSH, false), [ACCOUNT]);
  });

  it("appends the demo account last when the demo is on", () => {
    const usernames = accountsFromMessage(PUSH, true)?.map((account) => account.username);

    assert.deepEqual(usernames, ["alice", DEMO_USERNAME]);
  });

  it("returns null for a push that is not an account list", () => {
    assert.equal(accountsFromMessage('[{"username":1}]', false), null);
  });

  it("throws on a push that is not JSON", () => {
    assert.throws(() => accountsFromMessage("{", false), SyntaxError);
  });
});

interface FakeStream {
  readonly url: string;
  readonly push: (data: string) => void;
  readonly drop: () => void;
  closed: boolean;
}

describe("subscribeToAccounts", () => {
  let streams: FakeStream[];
  let pushed: Account[][];
  let errors: string[];

  const open: OpenStream = (url, onMessage, onError) => {
    const stream: FakeStream = { url, push: onMessage, drop: onError, closed: false };
    streams.push(stream);
    return {
      close: (): void => {
        stream.closed = true;
      },
    };
  };

  function subscribe(): () => void {
    return subscribeToAccounts(
      {
        onAccounts: (accounts) => {
          pushed.push(accounts);
        },
        onError: (message) => {
          errors.push(message);
        },
      },
      open,
    );
  }

  function firstStream(): FakeStream {
    const [stream] = streams;
    assert.ok(stream, "no stream was opened");
    return stream;
  }

  beforeEach(() => {
    streams = [];
    pushed = [];
    errors = [];
    mock.timers.enable({ apis: ["setTimeout"] });
  });

  afterEach(() => {
    mock.timers.reset();
  });

  it("opens the account stream", () => {
    subscribe();

    assert.deepEqual(
      streams.map((stream) => stream.url),
      [ACCOUNTS_STREAM_URL],
    );
  });

  it("hands each push to onAccounts", () => {
    subscribe();

    firstStream().push(PUSH);

    assert.deepEqual({ pushed, errors }, { pushed: [[ACCOUNT]], errors: [] });
  });

  it("reports a malformed push instead of handing it on", () => {
    subscribe();

    firstStream().push('[{"username":1}]');

    assert.deepEqual({ pushed, errors }, { pushed: [], errors: [UNEXPECTED_PAYLOAD_MESSAGE] });
  });

  it("closes a dropped stream and reports the lost connection", () => {
    subscribe();

    firstStream().drop();

    assert.deepEqual(
      { closed: firstStream().closed, errors },
      { closed: true, errors: [CONNECTION_LOST_MESSAGE] },
    );
  });

  it("reconnects exactly RETRY_DELAY_MS after a drop", () => {
    subscribe();
    firstStream().drop();

    mock.timers.tick(RETRY_DELAY_MS - 1);
    const beforeDelay = streams.length;
    mock.timers.tick(1);

    assert.deepEqual([beforeDelay, streams.length], [1, 2]);
  });

  it("closes the stream on unsubscribe", () => {
    const unsubscribe = subscribe();

    unsubscribe();

    assert.equal(firstStream().closed, true);
  });

  it("does not reconnect after a drop that follows unsubscribe", () => {
    const unsubscribe = subscribe();
    unsubscribe();

    firstStream().drop();
    mock.timers.tick(RETRY_DELAY_MS);

    assert.deepEqual({ streams: streams.length, errors }, { streams: 1, errors: [] });
  });

  it("cancels a pending reconnect on unsubscribe", () => {
    const unsubscribe = subscribe();
    firstStream().drop();

    unsubscribe();
    mock.timers.tick(RETRY_DELAY_MS);

    assert.equal(streams.length, 1);
  });
});

describe("openEventSource", () => {
  it("hands each server-sent message to onMessage", async () => {
    const server = await startServer((_request, response: ServerResponse) => {
      response.writeHead(200, { "Content-Type": "text/event-stream" });
      response.write(`data: ${PUSH}\n\n`);
    });

    const message = await new Promise<string>((resolve, reject) => {
      const source = openEventSource(
        server.url,
        (data) => {
          source.close();
          resolve(data);
        },
        () => {
          source.close();
          reject(new Error("The event stream failed"));
        },
      );
    });
    await server.close();

    assert.equal(message, PUSH);
  });

  it("calls onError when the stream cannot be opened", async () => {
    const server = await startServer((_request, response: ServerResponse) => {
      response.writeHead(500).end();
    });

    const failed = await new Promise<boolean>((resolve) => {
      const source = openEventSource(
        server.url,
        () => {
          source.close();
          resolve(false);
        },
        () => {
          source.close();
          resolve(true);
        },
      );
    });
    await server.close();

    assert.equal(failed, true);
  });
});
