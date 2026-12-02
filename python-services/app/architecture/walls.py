"""Canonical wall network for an orthogonal tiling of room rectangles.

Convention (applied everywhere in app.architecture): room polygons are WALL-CENTRELINE boundaries. A wall segment
between two rooms exists exactly once and is referenced by both rooms; exterior segments lie on the envelope and
are referenced by one room. Segments are split wherever another wall meets them (T and X junctions) and merged when
consecutive pieces separate the same rooms, so junctions connect and no coincident duplicates exist.
Thicknesses are concept-design defaults, not structural specifications.
"""
from dataclasses import dataclass

from app.architecture.planner import FloorLayout, Rect

EPS = 1e-6


@dataclass(frozen=True)
class WallSegment:
    start: tuple[float, float]
    end: tuple[float, float]
    rooms: frozenset[str]  # PlacedSpace keys on either side
    exterior: bool

    @property
    def length(self) -> float:
        return abs(self.end[0] - self.start[0]) + abs(self.end[1] - self.start[1])

    @property
    def horizontal(self) -> bool:
        return abs(self.start[1] - self.end[1]) < EPS


def _edges(key: str, r: Rect):
    yield ("h", r.y0, r.x0, r.x1, key)
    yield ("h", r.y1, r.x0, r.x1, key)
    yield ("v", r.x0, r.y0, r.y1, key)
    yield ("v", r.x1, r.y0, r.y1, key)


def build_walls(layout: FloorLayout) -> list[WallSegment]:
    lines: dict[tuple[str, float], list[tuple[float, float, str]]] = {}
    for space in layout.spaces:
        for rect in space.rects:
            for orient, at, a, b, key in _edges(space.key, rect):
                lines.setdefault((orient, round(at, 6)), []).append((a, b, key))
    walls: list[WallSegment] = []
    for (orient, at), spans in sorted(lines.items()):
        cuts = sorted({round(v, 6) for a, b, _ in spans for v in (a, b)})
        pieces: list[tuple[float, float, frozenset[str]]] = []
        for lo, hi in zip(cuts, cuts[1:]):
            if hi - lo < EPS:
                continue
            covering = [k for a, b, k in spans if a <= lo + EPS and b >= hi - EPS]
            # A key on both sides is the internal seam of a compound space: no wall there.
            owners = frozenset(k for k in covering if covering.count(k) == 1)
            if owners:
                pieces.append((lo, hi, owners))
        merged: list[tuple[float, float, frozenset[str]]] = []
        for piece in pieces:
            if merged and abs(merged[-1][1] - piece[0]) < EPS and merged[-1][2] == piece[2]:
                merged[-1] = (merged[-1][0], piece[1], piece[2])
            else:
                merged.append(piece)
        for lo, hi, owners in merged:
            start, end = ((lo, at), (hi, at)) if orient == "h" else ((at, lo), (at, hi))
            # The spaces tile the footprint, so a segment with a single owner lies on the outline.
            walls.append(WallSegment(start, end, owners, exterior=len(owners) == 1))
    return walls


def check_wall_network(layout: FloorLayout, walls: list[WallSegment]) -> list[str]:
    """Independent topology checks: returns blocking problem codes (empty when the network is sound)."""
    problems: list[str] = []
    seen = set()
    for wall in walls:
        key = (wall.start, wall.end)
        if key in seen:
            problems.append("WALL_DUPLICATE")
        seen.add(key)
        if len(wall.rooms) > 2:
            problems.append("WALL_MORE_THAN_TWO_SIDES")
        if wall.exterior and wall.length < 0.3 - 1e-9:
            problems.append("ENVELOPE_SLIVER")
    # Closed envelope: the exterior walls trace exactly the footprint outline (no gaps, no holes).
    from shapely.geometry import Polygon

    from app.architecture.planner import outline

    shape = outline(layout)
    perimeter = sum(w.length for w in walls if w.exterior)
    declared = sorted((round(c.x0, 3), round(c.y0, 3), round(c.x1, 3), round(c.y1, 3)) for c in layout.courtyards)
    holes = sorted(tuple(round(v, 3) for v in Polygon(h).bounds) for h in getattr(shape, "interiors", ()))
    enclosed = [d for d in declared if d in holes]
    if shape.geom_type != "Polygon" or holes != enclosed or abs(perimeter - shape.length) > 1e-3:
        problems.append("ENVELOPE_NOT_CLOSED")
    return sorted(set(problems))
