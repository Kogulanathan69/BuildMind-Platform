"""Road-facing orientation for the architectural engine (V3 Modules 01/10).

The engine places its entrance band on the low-Y side of the buildable region. To face the confirmed road,
the region is turned by an exact multiple of 90° so the front edge's outward normal points as close to -Y as
possible, concepts are generated, and every coordinate is turned back. Quarter turns are exact integer maps,
so axis-aligned geometry stays axis-aligned and no floating-point drift is introduced.

Limitation (documented, not hidden): a frontage that is not parallel to a land-frame axis is approximated by
the nearest quarter turn. A true road-aligned plan frame needs the V3 geometry contract's plan transform.
"""

from __future__ import annotations

from dataclasses import dataclass
from math import atan2, degrees, hypot

from shapely.geometry import Point, Polygon
from shapely.ops import transform

QUARTER_TURNS = (0, 1, 2, 3)


def _turn(k: int, x: float, y: float) -> tuple[float, float]:
    k %= 4
    if k == 0:
        return x, y
    if k == 1:  # 90° counter-clockwise
        return -y, x
    if k == 2:
        return -x, -y
    return y, -x


def turn_point(k: int, x: float, y: float) -> tuple[float, float]:
    tx, ty = _turn(k, x, y)
    return round(tx + 0.0, 4), round(ty + 0.0, 4)  # + 0.0 normalises -0.0


def turn_geometry(geom, k: int):
    return transform(lambda xs, ys, zs=None: tuple(zip(*[_turn(k, x, y) for x, y in zip(xs, ys)])), geom)


@dataclass(frozen=True)
class Frontage:
    edgeIndex: int
    outwardNormal: tuple[float, float]
    lengthM: float


def front_frontage(parcel: Polygon, ring: list[tuple[float, float]], roles: tuple[str, ...]) -> Frontage | None:
    """The longest FRONT edge and its outward unit normal, or None when no edge is a confirmed front."""
    best: Frontage | None = None
    for i, role in enumerate(roles):
        if role != "FRONT":
            continue
        (x0, y0), (x1, y1) = ring[i], ring[(i + 1) % len(ring)]
        length = hypot(x1 - x0, y1 - y0)
        if length <= 0:
            continue
        nx, ny = (y1 - y0) / length, -(x1 - x0) / length
        mx, my = (x0 + x1) / 2, (y0 + y1) / 2
        probe = max(1e-3, min(0.05, length / 100))
        if parcel.contains(Point(mx + nx * probe, my + ny * probe)):
            nx, ny = -nx, -ny
        if best is None or length > best.lengthM + 1e-9:
            best = Frontage(i, (nx, ny), length)
    return best


def quarter_turns_towards_road(normal: tuple[float, float]) -> int:
    """k such that turning by k×90° CCW brings ``normal`` closest to (0, -1)."""
    return min(QUARTER_TURNS, key=lambda k: (_turn(k, *normal)[1], k))  # most negative y wins


def angular_error_deg(normal: tuple[float, float], k: int) -> float:
    tx, ty = _turn(k, *normal)
    return abs(degrees(atan2(tx, -ty)))


def turn_floors(floors: list[dict], k: int) -> list[dict]:
    """Turn plan floors (0.1-draft geometry) by k quarter turns. Openings use wall offsets and are unchanged."""
    if k % 4 == 0:
        return floors
    out = []
    for floor in floors:
        rooms = []
        for room in floor["rooms"]:
            pts = [turn_point(k, p["x"], p["y"]) for p in room["polygon"]]
            if Polygon(pts).exterior.is_ccw != Polygon([(p["x"], p["y"]) for p in room["polygon"]]).exterior.is_ccw:
                pts = list(reversed(pts))  # quarter turns keep winding; guard kept for safety
            rooms.append({**room, "polygon": [{"x": x, "y": y} for x, y in pts]})
        walls = []
        for wall in floor["walls"]:
            sx, sy = turn_point(k, wall["start"]["x"], wall["start"]["y"])
            ex, ey = turn_point(k, wall["end"]["x"], wall["end"]["y"])
            walls.append({**wall, "start": {"x": sx, "y": sy}, "end": {"x": ex, "y": ey}})
        out.append({**floor, "rooms": rooms, "walls": walls})
    return out


def entrance_facing(floors: list[dict], normal: tuple[float, float], exterior_thickness: float) -> bool | None:
    """Whether the ground-floor entrance door sits on an exterior wall facing the road side.

    Returns None when no exterior door exists (reported separately by the engine's own gate).
    """
    ground = next((f for f in floors if f.get("level") == 0), None)
    if ground is None:
        return None
    walls = {w["id"]: w for w in ground["walls"]}
    pts = [(p["x"], p["y"]) for r in ground["rooms"] for p in r["polygon"]]
    if not pts:
        return None
    cx = sum(x for x, _ in pts) / len(pts)
    cy = sum(y for _, y in pts) / len(pts)
    entrances = [o for o in ground["openings"] if o["type"] == "door"
                 and abs(walls[o["wallId"]]["thickness"] - exterior_thickness) < 1e-9]
    if not entrances:
        return None
    for door in entrances:
        w = walls[door["wallId"]]
        mx = (w["start"]["x"] + w["end"]["x"]) / 2 - cx
        my = (w["start"]["y"] + w["end"]["y"]) / 2 - cy
        length = hypot(mx, my) or 1.0
        if (mx * normal[0] + my * normal[1]) / length > 0.5:
            return True
    return False
