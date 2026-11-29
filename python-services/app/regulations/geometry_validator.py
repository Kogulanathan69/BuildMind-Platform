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
