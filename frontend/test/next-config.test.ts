import assert from "node:assert/strict";
import { describe, it } from "node:test";

import nextConfig from "../next.config.ts";

describe("next.config headers", () => {
  it("forbids framing and type sniffing on every page and API answer", async () => {
    const rules = await nextConfig.headers?.();

    assert.deepEqual(rules, [
      {
        source: "/:path*",
        headers: [
          { key: "Content-Security-Policy", value: "frame-ancestors 'none'" },
          { key: "X-Frame-Options", value: "DENY" },
          { key: "X-Content-Type-Options", value: "nosniff" },
        ],
      },
    ]);
  });
});
