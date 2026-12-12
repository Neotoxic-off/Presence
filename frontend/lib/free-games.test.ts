import assert from "node:assert/strict";
import { describe, it } from "node:test";

import type { ClaimAllResult, FreeGame } from "./api.ts";
import {
  claimableCount,
  claimSummary,
  freeGameKind,
  freeGameStatus,
  needsBaseGame,
  type FreeGameKind,
  type FreeGameStatus,
  type Library,
} from "./free-games.ts";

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

describe("needsBaseGame", () => {
  const cases: [string, Pick<FreeGame, "baseAppId">, Library, boolean][] = [
    ["a DLC on an account whose library was not read", { baseAppId: 9 }, undefined, false],
    ["a game with no base", {}, [], false],
    ["a game with a null base", { baseAppId: null }, [], false],
    ["a DLC whose base is missing", { baseAppId: 9 }, [1], true],
    ["a DLC whose base is owned", { baseAppId: 9 }, [9], false],
  ];

  for (const [name, game, owned, expected] of cases) {
    it(`reads ${name} as ${String(expected)}`, () => {
      assert.equal(needsBaseGame(game, owned), expected);
    });
  }
});

type ClaimInput = Pick<FreeGame, "appId" | "permanentlyFree" | "packageId" | "baseAppId">;
const mixed: ClaimInput[] = [
  { appId: 1, permanentlyFree: true, packageId: null },
  { appId: 2, permanentlyFree: false, packageId: 7 },
  { appId: 3, permanentlyFree: false, packageId: null },
];
const dlc: ClaimInput = { appId: 4, permanentlyFree: false, packageId: 8, baseAppId: 9 };

describe("claimableCount", () => {
  const cases: [string, ClaimInput[], Library[], number][] = [
    ["an empty list is 0", [], [[]], 0],
    ["no account claims nothing", mixed, [], 0],
    ["store-only giveaways are left out", mixed.slice(2), [[]], 0],
    ["free-to-play and packaged giveaways count", mixed, [[]], 2],
    ["games already in the library are left out", mixed, [[1]], 1],
    [
      "nothing is left once every account owns them all",
      mixed,
      [
        [1, 2],
        [1, 2],
      ],
      0,
    ],
    ["a game one account still lacks counts", mixed, [[1, 2], [1]], 1],
    ["a DLC without its base game is left out", [...mixed, dlc], [[]], 2],
    ["a DLC counts when one account owns its base game", [...mixed, dlc], [[], [9]], 3],
    ["an unread library leaves every claimable game in", [...mixed, dlc], [undefined], 3],
    ["a stopped account (unread) still has what a running one owns", mixed, [[1, 2], undefined], 2],
  ];

  for (const [name, games, libraries, expected] of cases) {
    it(name, () => {
      assert.equal(claimableCount(games, libraries), expected);
    });
  }
});

describe("freeGameStatus", () => {
  const giveaway = mixed[1] ?? dlc;
  const storeOnly = mixed[2] ?? dlc;
  const cases: [string, ClaimInput, Library[], FreeGameStatus][] = [
    ["no account shows the kind", giveaway, [], "open"],
    ["one account still lacking it", giveaway, [[2], []], "open"],
    ["every account owning it", giveaway, [[2], [2]], "in-library"],
    ["an unread library is not proof of ownership", giveaway, [[2], undefined], "open"],
    ["a DLC no account can take for want of its base", dlc, [[], [1]], "needs-base"],
    ["a DLC owned by one, base missing on the other", dlc, [[4, 9], []], "needs-base"],
    ["a DLC one account can take", dlc, [[], [9]], "open"],
    ["a DLC on an unread library", dlc, [undefined], "open"],
    ["a store-only giveaway keeps its kind", storeOnly, [[]], "open"],
    ["a store-only giveaway every account owns", storeOnly, [[3]], "in-library"],
  ];

  for (const [name, game, libraries, expected] of cases) {
    it(`reads ${name} as ${expected}`, () => {
      assert.equal(freeGameStatus(game, libraries), expected);
    });
  }
});

describe("claimSummary", () => {
  const account = (
    username: string,
    ok: boolean,
    granted: number[],
  ): ClaimAllResult["accounts"][number] => ({
    username,
    result: { ok, granted, message: "m" },
  });
  const cases: [string, ClaimAllResult, string][] = [
    [
      "games added on several accounts",
      { accounts: [account("a", true, [1, 2]), account("b", true, [1])] },
      "Added 3 game(s) on 2 account(s)",
    ],
    [
      "an account that could not log on",
      { accounts: [account("a", true, [1]), account("b", false, [])] },
      "Added 1 game(s) on 1 account(s) · 1 failed",
    ],
    [
      "nothing new anywhere",
      { accounts: [account("a", true, []), account("b", true, [])] },
      "Nothing new on 2 account(s)",
    ],
  ];

  for (const [name, result, expected] of cases) {
    it(`sums up ${name}`, () => {
      assert.equal(claimSummary(result), expected);
    });
  }
});
