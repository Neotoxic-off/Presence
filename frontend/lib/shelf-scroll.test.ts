import assert from "node:assert/strict";
import { describe, it } from "node:test";

import { shelfEdges, type ShelfEdges } from "@/lib/shelf-scroll";

describe("shelfEdges", () => {
  const cases: [string, [number, number, number], ShelfEdges][] = [
    ["a row that fits has both ends reached", [0, 800, 800], { atStart: true, atEnd: true }],
    ["the first page has only more to the right", [0, 800, 2000], { atStart: true, atEnd: false }],
    ["a middle page has more on both sides", [600, 800, 2000], { atStart: false, atEnd: false }],
    ["the last page has only more to the left", [1200, 800, 2000], { atStart: false, atEnd: true }],
    [
      "a sub-pixel offset still counts as the start",
      [2, 800, 2000],
      { atStart: true, atEnd: false },
    ],
    ["just past the tolerance is not the start", [3, 800, 2000], { atStart: false, atEnd: false }],
    ["a sub-pixel gap still counts as the end", [1198, 800, 2000], { atStart: false, atEnd: true }],
  ];

  for (const [name, [scrollLeft, clientWidth, scrollWidth], expected] of cases) {
    it(name, () => {
      assert.deepEqual(shelfEdges(scrollLeft, clientWidth, scrollWidth), expected);
    });
  }
});
