import assert from "node:assert/strict";
import { describe, it } from "node:test";

import { areaPath, type ChartPoint, smoothPath } from "./trend-path.ts";

const RISE: ChartPoint[] = [
  { x: 0, y: 0 },
  { x: 6, y: 6 },
];

const PEAK: ChartPoint[] = [...RISE, { x: 12, y: 0 }];

describe("smoothPath", () => {
  const cases: [string, ChartPoint[], string][] = [
    ["no point draws nothing", [], ""],
    ["one point is a bare move", [{ x: 3, y: 4 }], "M 3 4"],
    [
      "two points are one curve with the ends as their own neighbours",
      RISE,
      "M 0 0 C 1 1, 5 5, 6 6",
    ],
    [
      "each inner point bends the curve toward its neighbours",
      PEAK,
      "M 0 0 C 1 1, 4 6, 6 6 C 8 6, 11 1, 12 0",
    ],
  ];

  for (const [name, points, expected] of cases) {
    it(name, () => {
      assert.equal(smoothPath(points), expected);
    });
  }
});

describe("areaPath", () => {
  const cases: [string, ChartPoint[], string][] = [
    ["no point draws nothing", [], ""],
    ["one point closes straight down to the baseline", [{ x: 3, y: 4 }], "M 3 4 L 3 10 L 3 10 Z"],
    [
      "the curve closes from its last point back under its first",
      RISE,
      "M 0 0 C 1 1, 5 5, 6 6 L 6 10 L 0 10 Z",
    ],
  ];

  for (const [name, points, expected] of cases) {
    it(name, () => {
      assert.equal(areaPath(points, 10), expected);
    });
  }
});
