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
DRIVEWAY_WIDTH_M = 3.0  # design default
MAX_SETBACK_M = 15.0  # how far a bay may sit behind the frontage, reached by a driveway (design default)
CLEAR_M = 0.3  # kept from the building face (design default)
STEP_M = 0.25


@dataclass
class SiteLayout:
    bays: list[list[tuple[float, float]]] = field(default_factory=list)
    driveways: list[list[tuple[float, float]]] = field(default_factory=list)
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
    # Fallback: bays set back from the frontage, each reached by a straight driveway from the road edge.
    if len(out.bays) < spaces:
        for t in candidates:
            if len(out.bays) >= spaces:
                break
            for depth in [d * STEP_M for d in range(1, int(MAX_SETBACK_M / STEP_M) + 1)]:
                drive_t = t + (BAY_WIDTH_M - DRIVEWAY_WIDTH_M) / 2
                d_origin = (a[0] + u[0] * drive_t, a[1] + u[1] * drive_t)
                drive = Polygon(_rect(d_origin, u, n, DRIVEWAY_WIDTH_M, depth))
                b_origin = (a[0] + u[0] * t + n[0] * depth, a[1] + u[1] * t + n[1] * depth)
                bay = Polygon(_rect(b_origin, u, n, BAY_WIDTH_M, BAY_DEPTH_M))
                if land.buffer(1e-6).covers(bay) and land.buffer(1e-6).covers(drive) and not bay.intersects(occupied) \
                        and not drive.intersects(occupied.difference(Polygon(out.path) if out.path else Polygon())):
                    out.bays.append([(round(x, 4), round(y, 4)) for x, y in bay.exterior.coords[:-1]])
                    out.driveways.append([(round(x, 4), round(y, 4)) for x, y in drive.exterior.coords[:-1]])
                    occupied = occupied.union(bay).union(drive)
                    break
    if len(out.bays) < spaces:
        out.diagnostics.append("PARKING_NOT_FULLY_ACCOMMODATED")
    out.diagnostics.append("SITE_ACCESS_DESIGN_DEFAULTS")
    return out


def validate_site_access(doc: dict) -> dict:
    """Independent checks of bm-geometry site elements: every bay inside the parcel, clear of the building, at
    least design-default size, and connected to the confirmed road frontage directly or through a driveway that
    touches both; the pedestrian path reaches the frontage. Vehicle manoeuvring on the road side needs the road
    width, which is not surveyed, so it is always REVIEW_REQUIRED (never assumed adequate)."""
    from shapely.ops import unary_union

    site = doc.get("site")
    issues: list[dict] = []
    results: list[dict] = []
    if not site:
        return {"checks": [], "issues": [{"code": "SITE_NOT_ESTABLISHED"}], "passed": False}
    ring = [(p["x"], p["y"]) for p in site["parcel"]]
    land = Polygon(ring)
    fronts = unary_union([LineString([ring[e["index"]], ring[(e["index"] + 1) % len(ring)]]) for e in site["edges"]
                          if e["role"] == "FRONT"])
    ground = next(f for f in doc["floors"] if f["level"] == 0)
    ext = max((w["thicknessM"] for w in ground["walls"] if w["kind"] == "EXTERIOR"), default=0.23)
    building = unary_union([Polygon([(p["x"], p["y"]) for p in s["polygon"]]) for s in ground["spaces"]]).buffer(ext / 2, join_style="mitre")
    els = doc.get("siteElements", [])
    drives = [Polygon([(p["x"], p["y"]) for p in e["polygon"]]) for e in els if e["kind"] == "DRIVEWAY"]
    for i, e in enumerate(els):
        poly = Polygon([(p["x"], p["y"]) for p in e["polygon"]])
        codes = []
        if not land.buffer(1e-3).covers(poly):
            codes.append("OUTSIDE_PARCEL")
        if poly.intersection(building).area > 1e-6:
            codes.append("INTERSECTS_BUILDING")
        if e["kind"] == "PARKING_BAY":
            x0, y0, x1, y1 = poly.minimum_rotated_rectangle.bounds
            sides = sorted(LineString(poly.exterior.coords[k:k + 2]).length for k in range(4))
            if sides[0] < BAY_WIDTH_M - 1e-3 or sides[-1] < BAY_DEPTH_M - 1e-3:
                codes.append("BAY_BELOW_DESIGN_SIZE")
            direct = not fronts.is_empty and poly.boundary.intersection(fronts.buffer(1e-3)).length >= BAY_WIDTH_M - 1e-3
            via = any(d.buffer(1e-3).intersects(poly) and d.boundary.intersection(fronts.buffer(1e-3)).length >= DRIVEWAY_WIDTH_M - 1e-3
                      for d in drives)
            if not (direct or via):
                codes.append("NO_ROAD_ACCESS")
            results.append({"element": i, "kind": e["kind"], "access": "DIRECT" if direct else "DRIVEWAY" if via else "NONE",
                            "manoeuvring": "REVIEW_REQUIRED", "issues": codes})
        elif e["kind"] == "PEDESTRIAN_PATH":
            if fronts.is_empty or not poly.buffer(1e-3).intersects(fronts):
                codes.append("PATH_NOT_CONNECTED_TO_ROAD")
            if not poly.buffer(0.05).intersects(building):
                codes.append("PATH_NOT_CONNECTED_TO_ENTRANCE")
            results.append({"element": i, "kind": e["kind"], "issues": codes})
        else:
            results.append({"element": i, "kind": e["kind"], "issues": codes})
        issues += [{"code": c, "element": i} for c in codes]
    notes = ["Road width is not surveyed: vehicle manoeuvring into and out of bays is REVIEW_REQUIRED."] if any(
        r["kind"] == "PARKING_BAY" for r in results) else []
    return {"version": "bm-site-access/1", "checks": results, "issues": issues, "passed": not issues, "notes": notes}
