import assert from "node:assert/strict";
import { describe, it } from "node:test";

import { copyText } from "./clipboard.ts";

function clipboardThat(write: (text: string) => Promise<void>): Clipboard {
  const written: Pick<Clipboard, "writeText"> = { writeText: write };
  return written as Clipboard;
}

function refusingClipboard(): Clipboard {
  return clipboardThat(() => Promise.reject(new DOMException("denied", "NotAllowedError")));
}

describe("copyText", () => {
  it("copies through the clipboard when the browser has one", async () => {
    const copied: string[] = [];
    const clipboard = clipboardThat((text) => {
      copied.push(text);
      return Promise.resolve();
    });

    assert.deepEqual(
      [await copyText("prs_abc", clipboard, () => false), copied],
      [true, ["prs_abc"]],
    );
  });

  it("copies the selection outside a secure context, before any await", () => {
    let selectionCopied = false;

    void copyText("prs_abc", undefined, () => {
      selectionCopied = true;
      return true;
    });

    assert.equal(selectionCopied, true);
  });

  it("answers the fallback's result outside a secure context", async () => {
    assert.deepEqual(
      [
        await copyText("prs_abc", undefined, () => true),
        await copyText("prs_abc", undefined, () => false),
      ],
      [true, false],
    );
  });

  it("falls back to the selection when the browser refuses the write", async () => {
    assert.deepEqual(
      [
        await copyText("prs_abc", refusingClipboard(), () => true),
        await copyText("prs_abc", refusingClipboard(), () => false),
      ],
      [true, false],
    );
  });
});
