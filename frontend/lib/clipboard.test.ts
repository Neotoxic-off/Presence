import assert from "node:assert/strict";
import { describe, it } from "node:test";

import { copyText } from "./clipboard.ts";

function clipboardThat(write: (text: string) => Promise<void>): Clipboard {
  const written: Pick<Clipboard, "writeText"> = { writeText: write };
  return written as Clipboard;
}

describe("copyText", () => {
  it("copies through the clipboard when the browser has one", async () => {
    const copied: string[] = [];
    const clipboard = clipboardThat((text) => {
      copied.push(text);
      return Promise.resolve();
    });

    assert.deepEqual([await copyText("prs_abc", clipboard), copied], [true, ["prs_abc"]]);
  });

  it("answers false outside a secure context, where there is no clipboard", async () => {
    assert.equal(await copyText("prs_abc", undefined), false);
  });

  it("answers false when the browser refuses the write", async () => {
    const clipboard = clipboardThat(() =>
      Promise.reject(new DOMException("denied", "NotAllowedError")),
    );

    assert.equal(await copyText("prs_abc", clipboard), false);
  });
});
