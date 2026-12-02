"""Site access planning: parking bays with road access and a pedestrian path (V3 Module 18).

Bays are laid perpendicular to the confirmed road frontage, starting at the boundary (direct road access), and
must lie inside the parcel and clear of the building's outer face. The pedestrian path runs from the entrance
door to the frontage. Dimensions are DESIGN DEFAULTS for a concept (not legal values); a reviewed parking rule
is checked separately by the regulation validator. Nothing is placed when there is no confirmed frontage.
"""

from __future__ import annotations

from dataclasses import dataclass, field
from math import hypot

from shapely.geometry import LineString, Point, Polygon

BAY_WIDTH_M = 2.5  # design default
BAY_DEPTH_M = 5.0  # design default
PATH_WIDTH_M = 1.2  # design default
CLEAR_M = 0.3  # kept from the building face (design default)
STEP_M = 0.25


@dataclass
class SiteLayout:
    bays: list[list[tuple[float, float]]] = field(default_factory=list)
    path: list[tuple[float, float]] | None = None
    diagnostics: list[str] = field(default_factory=list)


def _rect(origin, u, n, along, depth):
    ox, oy = origin
    return [(ox, oy), (ox + u[0] * along, oy + u[1] * along),
            (ox + u[0] * along + n[0] * depth, oy + u[1] * along + n[1] * depth), (ox + n[0] * depth, oy + n[1] * depth)]


def plan_site_access(parcel: list[tuple[float, float]], roles: tuple[str, ...], building: Polygon,
                     entrance: tuple[float, float] | None, spaces: int) -> SiteLayout:
    out = SiteLayout()
    land = Polygon(parcel)
    fronts = [i for i, r in enumerate(roles) if r == "FRONT"]
    if not fronts:
        out.diagnostics.append("SITE_ACCESS_FRONTAGE_NOT_ESTABLISHED")
        return out
    i = max(fronts, key=lambda k: hypot(parcel[(k + 1) % len(parcel)][0] - parcel[k][0], parcel[(k + 1) % len(parcel)][1] - parcel[k][1]))
    a, b = parcel[i], parcel[(i + 1) % len(parcel)]
    length = hypot(b[0] - a[0], b[1] - a[1])
    u = ((b[0] - a[0]) / length, (b[1] - a[1]) / length)
    n = (-u[1], u[0])
    mid = ((a[0] + b[0]) / 2 + n[0] * 0.01, (a[1] + b[1]) / 2 + n[1] * 0.01)
    if not land.contains(Point(mid)):
        n = (-n[0], -n[1])
    keepout = building.buffer(CLEAR_M, join_style="mitre")
    occupied = keepout

    # Pedestrian path first (entrance to frontage), so bays never block it.
    if entrance is not None:
        foot = LineString([a, b]).interpolate(LineString([a, b]).project(Point(entrance)))
        path = LineString([entrance, (foot.x, foot.y)]).buffer(PATH_WIDTH_M / 2, cap_style="flat")
        if land.buffer(1e-6).covers(path):
            out.path = [(round(x, 4), round(y, 4)) for x, y in list(path.exterior.coords)[:-1]]
            occupied = occupied.union(path)
        else:
            out.diagnostics.append("PEDESTRIAN_PATH_NOT_ACCOMMODATED")

    t = 0.0
    centre = (length / 2) if entrance is None else LineString([a, b]).project(Point(entrance))
    candidates = []
    while t + BAY_WIDTH_M <= length + 1e-9:
        candidates.append(t)
        t += STEP_M
    candidates.sort(key=lambda v: (abs(v + BAY_WIDTH_M / 2 - centre), v))
    for t in candidates:
        if len(out.bays) >= spaces:
            break
        origin = (a[0] + u[0] * t, a[1] + u[1] * t)
        bay = Polygon(_rect(origin, u, n, BAY_WIDTH_M, BAY_DEPTH_M))
        if land.buffer(1e-6).covers(bay) and not bay.intersects(occupied):
            out.bays.append([(round(x, 4), round(y, 4)) for x, y in bay.exterior.coords[:-1]])
            occupied = occupied.union(bay)
    if len(out.bays) < spaces:
        out.diagnostics.append("PARKING_NOT_FULLY_ACCOMMODATED")
    out.diagnostics.append("SITE_ACCESS_DESIGN_DEFAULTS")
    return out
