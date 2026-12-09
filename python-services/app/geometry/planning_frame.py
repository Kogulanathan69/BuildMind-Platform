"""Reversible local planning frame for land that does not sit square to its coordinate system.

The architectural steps (walls, furniture, editing, dimensions) assume walls run along the axes. For rotated land they
work in a frame turned about the coordinate origin, and every result is turned back, so confirmed land geometry and
saved plans stay in the land's own coordinates. The angle is read from the geometry itself, so nothing extra has to be
stored: a plan whose walls run along the axes has angle 0 and is not touched.

Points are the ``{"x", "y"}`` objects of the contracts. Scalar values that are relative to the building's own axes
(furniture rectangles, section cut positions) are not points and are left as they are.
"""
from __future__ import annotations

import math

STORED_PLACES = 9   # land-frame coordinates: fine enough that turned shared walls leave no measurable overlap
WORKING_PLACES = 4  # planning-frame coordinates: rounding here removes the round-trip noise
_NO_TURN_DEG = 0.01


def normalise(degrees: float) -> float:
    """Direction modulo a quarter turn, in [-45, 45), to 3 decimals; 0 when effectively square."""
    value = round((degrees + 45.0) % 90.0 - 45.0, 3)
    return 0.0 if abs(value) < _NO_TURN_DEG else value


def edge_angle(start: tuple[float, float], end: tuple[float, float]) -> float:
    return normalise(math.degrees(math.atan2(end[1] - start[1], end[0] - start[0])))


def plan_angle(floors) -> float:
    """The angle of a plan: the direction most of its wall length shares (rooms when a plan has no walls).

    Unreadable input answers 0, so the caller's own contract check rejects it as before.
    """
    try:
        return _plan_angle(floors)
    except (AttributeError, KeyError, TypeError):
        return 0.0


def _plan_angle(floors) -> float:
    segments = [((w["start"]["x"], w["start"]["y"]), (w["end"]["x"], w["end"]["y"]))
                for f in floors for w in f.get("walls", [])]
    if not segments:
        for floor in floors:
            for room in floor.get("rooms", floor.get("spaces", [])):
                ring = [(p["x"], p["y"]) for p in room["polygon"]]
                segments += list(zip(ring, ring[1:] + ring[:1]))
    groups: dict[int, list] = {}
    for start, end in segments:
        length = math.dist(start, end)
        angle = edge_angle(start, end)
        group = groups.setdefault(round(angle * 10), [0.0, 0.0, angle])  # total length, longest, its angle
        group[0] += length
        if length > group[1]:
            group[1], group[2] = length, angle
    return max(groups.values(), key=lambda g: g[0])[2] if groups else 0.0


def turn_xy(x: float, y: float, degrees: float, places: int = WORKING_PLACES) -> tuple[float, float]:
    a = math.radians(degrees)
    c, s = math.cos(a), math.sin(a)
    return round(x * c - y * s, places) + 0.0, round(x * s + y * c, places) + 0.0


def turn_points(value, degrees: float, places: int = WORKING_PLACES):
    """A copy of a JSON-like value with every ``x``/``y`` point turned counter-clockwise by ``degrees``."""
    if isinstance(value, list):
        return [turn_points(v, degrees, places) for v in value]
    if isinstance(value, tuple):
        return tuple(turn_points(v, degrees, places) for v in value)
    if not isinstance(value, dict):
        return value
    if all(isinstance(value.get(k), (int, float)) for k in ("x", "y")):
        x, y = turn_xy(value["x"], value["y"], degrees, places)
        return {**value, "x": x, "y": y}
    return {k: turn_points(v, degrees, places) for k, v in value.items()}


def turn_ring(ring, degrees: float, places: int = WORKING_PLACES) -> list[tuple[float, float]]:
    return [turn_xy(x, y, degrees, places) for x, y in ring]


def level_document(doc: dict, degrees: float) -> dict:
    """A bm-geometry/3.x document in its planning frame (north bearing follows the turn), resealed."""
    from app.geometry.contract_v3 import integrity_hash

    levelled = turn_points(doc, -degrees)
    site = levelled.get("site")
    if site and site.get("northBearingDeg") is not None:
        levelled["site"] = {**site, "northBearingDeg": round((site["northBearingDeg"] + degrees) % 360, 6)}
    levelled["integrityHash"] = integrity_hash(levelled)
    return levelled


def planning_angles(ring, roles) -> list[float]:
    """Angles worth trying for a parcel, best first: along the road, along the longest edge, as stored."""
    edges = list(zip(ring, ring[1:] + ring[:1]))
    fronts = [e for e, role in zip(edges, roles) if role == "FRONT"]
    preferred = [edge_angle(*max(group, key=lambda e: math.dist(*e))) for group in (fronts, edges) if group]
    return list(dict.fromkeys([*preferred, 0.0]))
