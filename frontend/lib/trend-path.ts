export interface ChartPoint {
  readonly x: number;
  readonly y: number;
}

/** Catmull-Rom curve through the points as cubic Bézier SVG path data; "" without points. */
export function smoothPath(points: readonly ChartPoint[]): string {
  const [first, ...rest] = points;
  if (first === undefined) {
    return "";
  }
  let path = `M ${first.x} ${first.y}`;
  let p0 = first;
  let p1 = first;
  for (const [index, p2] of rest.entries()) {
    const p3 = rest[index + 1] ?? p2;
    const c1x = p1.x + (p2.x - p0.x) / 6;
    const c1y = p1.y + (p2.y - p0.y) / 6;
    const c2x = p2.x - (p3.x - p1.x) / 6;
    const c2y = p2.y - (p3.y - p1.y) / 6;
    path += ` C ${c1x} ${c1y}, ${c2x} ${c2y}, ${p2.x} ${p2.y}`;
    p0 = p1;
    p1 = p2;
  }
  return path;
}

/** The curve closed down to the baseline, for the filled area; "" without points. */
export function areaPath(points: readonly ChartPoint[], baselineY: number): string {
  const first = points.at(0);
  const last = points.at(-1);
  if (first === undefined || last === undefined) {
    return "";
  }
  return `${smoothPath(points)} L ${last.x} ${baselineY} L ${first.x} ${baselineY} Z`;
}
