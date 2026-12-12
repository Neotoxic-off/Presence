import assert from "node:assert/strict";
import { describe, it } from "node:test";

import type { FreeGame } from "./api.ts";
import { claimableCount, freeGameKind, type FreeGameKind } from "./free-games.ts";

type KindInput = Pick<FreeGame, "permanentlyFree" | "packageId">;

describe("freeGameKind", () => {
  const cases: [string, KindInput, FreeGameKind][] = [
    ["plain free-to-play", { permanentlyFree: true, packageId: null }, "free-to-play"],
    ["free-to-play wins over a package", { permanentlyFree: true, packageId: 42 }, "free-to-play"],
    ["a promo with a free package", { permanentlyFree: false, packageId: 42 }, "giveaway"],
    ["a promo with no package", { permanentlyFree: false, packageId: null }, "store-only"],
    ["a promo with the field left out", { permanentlyFree: false }, "store-only"],
  ];

  for (const [name, game, expected] of cases) {
    it(`reads ${name} as ${expected}`, () => {
      assert.equal(freeGameKind(game), expected);
    });
  }
});

describe("claimableCount", () => {
  type CountInput = Pick<FreeGame, "appId" | "permanentlyFree" | "packageId">;
  const mixed: CountInput[] = [
    { appId: 1, permanentlyFree: true, packageId: null },
    { appId: 2, permanentlyFree: false, packageId: 7 },
    { appId: 3, permanentlyFree: false, packageId: null },
  ];
  const cases: [string, CountInput[], number[], number][] = [
    ["an empty list is 0", [], [], 0],
    [
      "store-only giveaways are left out",
      [{ appId: 3, permanentlyFree: false, packageId: null }],
      [],
      0,
    ],
    ["free-to-play and packaged giveaways count", mixed, [], 2],
    ["games already in the library are left out", mixed, [1], 1],
    ["nothing is left once the account owns them all", mixed, [1, 2], 0],
  ];

  for (const [name, games, owned, expected] of cases) {
    it(name, () => {
      assert.equal(claimableCount(games, owned), expected);
    });
  }
});
