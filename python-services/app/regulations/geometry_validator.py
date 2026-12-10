"""Shared floor-plan metrics extraction (ground coverage & FAR) for generation & validation."""

from __future__ import annotations

from typing import Iterable


def _poly_area(pts: Iterable[dict | object]) -> float:
    coords = [
        (float(p["x"] if isinstance(p, dict) else p.x), float(p["y"] if isinstance(p, dict) else p.y))
        for p in pts
    ]
    if len(coords) < 3:
        return 0.0
    total = 0.0
    for i in range(len(coords) - 1):
        x0, y0 = coords[i]
        x1, y1 = coords[i + 1]
        total += x0 * y1 - x1 * y0
    return abs(total) * 0.5


HABITABLE_ROOM_TYPES = frozenset({"livingRoom", "bedroom", "kitchen", "diningRoom", "study"})


def _poly_min_span(pts: Iterable[dict | object]) -> float:
    coords = [
        (float(p["x"] if isinstance(p, dict) else p.x), float(p["y"] if isinstance(p, dict) else p.y))
        for p in pts
    ]
    if len(coords) < 3:
        return 0.0
    xs = [c[0] for c in coords]
    ys = [c[1] for c in coords]
    return min(max(xs) - min(xs), max(ys) - min(ys))


def measure_floor_areas(floors: list[dict | object]) -> tuple[float, float, int]:
    """Return (ground_footprint_area_m2, total_floor_area_m2, floor_count)."""
    ground = 0.0
    total = 0.0
    for floor in floors:
        level = floor["level"] if isinstance(floor, dict) else floor.level
        rooms = floor["rooms"] if isinstance(floor, dict) else floor.rooms
        floor_area = 0.0
        for room in rooms:
            poly = room["polygon"] if isinstance(room, dict) else room.polygon
            floor_area += _poly_area(poly)
        total += floor_area
        if level == 0:
            ground += floor_area
    return ground, total, len(floors)


def inspect_plan_metrics(floors: list[dict | object]) -> tuple[int, list[tuple[str, float, float]], bool]:
    """Return (garage_count, [(room_type, area_m2, min_span_m)], all_habitable_have_window)."""
    garage_count = 0
    room_stats: list[tuple[str, float, float]] = []
    any_missing_window = False
    for floor in floors:
        rooms = floor["rooms"] if isinstance(floor, dict) else floor.rooms
        openings = floor["openings"] if isinstance(floor, dict) else floor.openings
        window_walls = set()
        for op in openings or ():
            otype = op["type"] if isinstance(op, dict) else op.type
            if otype == "window":
                window_walls.add(str(op["wallId"] if isinstance(op, dict) else op.wallId))
        for room in rooms:
            rtype = room["type"] if isinstance(room, dict) else room.type
            poly = room["polygon"] if isinstance(room, dict) else room.polygon
            wids = room["wallIds"] if isinstance(room, dict) else room.wallIds
            area = _poly_area(poly)
            span = _poly_min_span(poly)
            room_stats.append((rtype, area, span))
            if rtype == "garage":
                garage_count += 1
            if rtype in HABITABLE_ROOM_TYPES and not any(str(w) in window_walls for w in (wids or ())):
                any_missing_window = True
    return garage_count, room_stats, not any_missing_window
