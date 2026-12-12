/** Sub-pixel scroll positions count as the edge, so an arrow never stays on for half a pixel. */
const EDGE_TOLERANCE_PX = 2;

export interface ShelfEdges {
  /** Nothing to the left: the previous arrow is off. */
  atStart: boolean;
  /** Nothing to the right: the next arrow is off. */
  atEnd: boolean;
}

/** Which ends of a horizontal shelf are reached, from its scroll metrics. */
export function shelfEdges(
  scrollLeft: number,
  clientWidth: number,
  scrollWidth: number,
): ShelfEdges {
  return {
    atStart: scrollLeft <= EDGE_TOLERANCE_PX,
    atEnd: scrollLeft + clientWidth >= scrollWidth - EDGE_TOLERANCE_PX,
  };
}
