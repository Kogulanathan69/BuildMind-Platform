"""Authoritative staircase geometry for bm-geometry/3.1 (Work Package 03).

For every pair of consecutive levels, the stair spaces that overlap in plan are one staircase. Its flights,
individual risers (nosing lines), landings, the opening in the upper floor slab and the arrival point are fitted
inside the stair space's CLEAR rectangle (wall faces, not centrelines) and stored once, so floor plans, sections and
every export draw the same staircase.

All dimensions below are CONCEPT-DESIGN DEFAULTS (``STAIR_DESIGN_DEFAULTS``), never legal requirements: the
riser height, going, width and headroom that a Sri Lankan authority requires are rule-level facts that are not
reviewed here, so every staircase carries ``legalStatus = REVIEW_REQUIRED`` and its assumptions.

Types tried in order: STRAIGHT (one flight), U_SHAPED (two flights side by side with a half landing at the far
end), L_SHAPED (quarter landing). If none fits, no staircase is invented: STAIR_GEOMETRY_NOT_FITTED is reported.
"""
from __future__ import annotations

from math import ceil

STAIR_DESIGN_DEFAULTS = {
    "maxRiserM": 0.175, "goingM": 0.25, "minWidthM": 0.9, "maxWidthM": 1.2, "wellGapM": 0.1,
    "approachM": 0.3, "slabM": 0.15, "minHeadroomM": 2.0,
}


def _clear_rect(space, walls: dict) -> tuple[float, float, float, float]:
    xs = [p.x for p in space.polygon]
    ys = [p.y for p in space.polygon]
    x0, y0, x1, y1 = min(xs), min(ys), max(xs), max(ys)
    inset = {"x0": 0.0, "x1": 0.0, "y0": 0.0, "y1": 0.0}
    for wid in space.wallIds:
        w = walls.get(wid)
        if w is None:
            continue
        half = w.thicknessM / 2
        if abs(w.start.y - w.end.y) < 1e-9:
            side = "y0" if abs(w.start.y - y0) < 1e-6 else "y1" if abs(w.start.y - y1) < 1e-6 else None
        else:
            side = "x0" if abs(w.start.x - x0) < 1e-6 else "x1" if abs(w.start.x - x1) < 1e-6 else None
        if side:
            inset[side] = max(inset[side], half)
    return x0 + inset["x0"], y0 + inset["y0"], x1 - inset["x1"], y1 - inset["y1"]


def _door_point(space, floor, walls):
    for o in floor.openings:
        if o.kind == "door" and o.wallId in space.wallIds:
            w = walls[o.wallId]
            length = ((w.end.x - w.start.x) ** 2 + (w.end.y - w.start.y) ** 2) ** 0.5 or 1.0
            m = (o.offsetM + o.widthM / 2) / length
            return w.start.x + (w.end.x - w.start.x) * m, w.start.y + (w.end.y - w.start.y) * m
    return None


def _overlap(a, b) -> float:
    from shapely.geometry import Polygon

    pa = Polygon([(p.x, p.y) for p in a.polygon])
    pb = Polygon([(p.x, p.y) for p in b.polygon])
    return pa.intersection(pb).area


class _Frame:
    """Local stair frame: u runs along the long side from the approach end, v across it."""

    def __init__(self, rect, door):
        x0, y0, x1, y1 = rect
        self.along_x = (x1 - x0) >= (y1 - y0)
        self.long = (x1 - x0) if self.along_x else (y1 - y0)
        self.short = (y1 - y0) if self.along_x else (x1 - x0)
        self.rect = rect
        mid = (x0 + x1) / 2 if self.along_x else (y0 + y1) / 2
        d = door[0] if (door and self.along_x) else door[1] if door else None
        self.flip = d is not None and d > mid  # approach from the far end when the door is there

    def world(self, u: float, v: float) -> tuple[float, float]:
        x0, y0, x1, y1 = self.rect
        if self.flip:
            u = self.long - u
        return (round(x0 + u, 6), round(y0 + v, 6)) if self.along_x else (round(x0 + v, 6), round(y0 + u, 6))

    def poly(self, u0, v0, u1, v1):
        return [self.world(u0, v0), self.world(u1, v0), self.world(u1, v1), self.world(u0, v1)]


def _fit(frame: _Frame, n: int, d: dict, preferred: str | None = None):
    if preferred:
        order = [preferred] + [t for t in ("STRAIGHT", "U_SHAPED", "L_SHAPED") if t != preferred]
        for kind in order:
            got = _fit(frame, n, d, None) if kind == "_" else _fit_one(frame, n, d, kind)
            if got[0]:
                return got
        return None, 0.0
    for kind in ("STRAIGHT", "U_SHAPED", "L_SHAPED"):
        got = _fit_one(frame, n, d, kind)
        if got[0]:
            return got
    return None, 0.0


def _fit_one(frame: _Frame, n: int, d: dict, kind: str):
    g, a = d["goingM"], d["approachM"]
    if kind == "STRAIGHT":
        width = min(frame.short, d["maxWidthM"])
        ok = width >= d["minWidthM"] and a + (n - 1) * g + d["minWidthM"] <= frame.long + 1e-9
        return ("STRAIGHT", width) if ok else (None, 0.0)
    if kind == "U_SHAPED":
        w = min((frame.short - d["wellGapM"]) / 2, d["maxWidthM"])
        n1 = ceil(n / 2)
        ok = w >= d["minWidthM"] and a + (n1 - 1) * g + w <= frame.long + 1e-9
        return ("U_SHAPED", w) if ok else (None, 0.0)
    return _fit_l(frame, n, d)


def _fit_l(frame: _Frame, n: int, d: dict):
    g, a = d["goingM"], d["approachM"]
    w = min(frame.short, d["maxWidthM"]) if frame.short < 2 * d["minWidthM"] else d["minWidthM"]
    for n1 in range(n - 2, 1, -1):
        n2 = n - n1
        if a + (n1 - 1) * g + w <= frame.long + 1e-9 and w + (n2 - 1) * g + 0.0 <= frame.short + 1e-9 and w >= d["minWidthM"]:
            return "L_SHAPED", w
    return None, 0.0


def derive_stairs(floors, levels, floor_to_floor: float, f2f_source: str, preferences: dict[str, str] | None = None):
    """Return (stairs, stair opening voids, warnings) for bm-geometry/3.1."""
    from app.geometry.contract_v3 import Pt, Stair, StairFlight, StairLanding, Void, _r

    d = STAIR_DESIGN_DEFAULTS
    by_level = {f.level: f for f in floors}
    stairs, voids, warnings = [], [], []
    for lower_level in sorted(by_level):
        upper = by_level.get(lower_level + 1)
        lower = by_level[lower_level]
        lows = [s for s in lower.spaces if s.category == "STAIR"]
        if upper is None:
            continue
        ups = [s for s in upper.spaces if s.category == "STAIR"]
        for low in lows:
            match = max(ups, key=lambda u: _overlap(low, u), default=None)
            if match is None or _overlap(low, match) < 1.0:
                warnings.append("STAIR_NOT_CONTINUOUS")
                continue
            walls = {w.id: w for w in lower.walls}
            rect = _clear_rect(low, walls)
            frame = _Frame(rect, _door_point(low, lower, walls))
            n = ceil(round(floor_to_floor / d["maxRiserM"], 6))
            r = floor_to_floor / n
            kind, w = _fit(frame, n, d, (preferences or {}).get(low.id))
            if kind is None:
                warnings.append("STAIR_GEOMETRY_NOT_FITTED")
                continue
            g, a = d["goingM"], d["approachM"]
            sid = f"stair-{lower_level}-{low.id[-8:]}"
            flights, landings = [], []

            def flight(fid, u0, v0, v1, risers, base, sign=1, along_u=True):
                lines = []
                for i in range(risers):
                    if along_u:
                        u = u0 + sign * i * g
                        lines.append([Pt(x=_r(x), y=_r(y)) for x, y in (frame.world(u, v0), frame.world(u, v1))])
                    else:
                        v = v0 + i * g
                        lines.append([Pt(x=_r(x), y=_r(y)) for x, y in (frame.world(u0, v), frame.world(u0 + v1, v))])
                if along_u:
                    sc, ec = frame.world(u0, (v0 + v1) / 2), frame.world(u0 + sign * (risers - 1) * g, (v0 + v1) / 2)
                    width = abs(v1 - v0)
                else:
                    sc, ec = frame.world(u0 + v1 / 2, v0), frame.world(u0 + v1 / 2, v0 + (risers - 1) * g)
                    width = v1
                flights.append(StairFlight(id=fid, startCentre=Pt(x=_r(sc[0]), y=_r(sc[1])), endCentre=Pt(x=_r(ec[0]), y=_r(ec[1])),
                                           widthM=_r(width), risers=risers, treadLines=lines, baseHeightM=_r(base)))

            if kind == "STRAIGHT":
                flight(f"{sid}-f1", a, 0.0, w, n, 0.0)
                top_u = a + (n - 1) * g
                opening = frame.poly(0.0, 0.0, top_u, w)
                arrival = frame.world(top_u + d["minWidthM"] / 2, w / 2)
                headroom = None  # the opening spans the whole flight
            elif kind == "U_SHAPED":
                n1 = ceil(n / 2)
                n2 = n - n1
                run = (max(n1, n2) - 1) * g
                flight(f"{sid}-f1", a, 0.0, w, n1, 0.0)
                land_u0 = a + run
                landings.append(StairLanding(id=f"{sid}-l1", polygon=[Pt(x=_r(x), y=_r(y)) for x, y in
                                                                      frame.poly(land_u0, 0.0, min(frame.long, land_u0 + w), frame.short)],
                                             heightM=_r(n1 * r)))
                flight(f"{sid}-f2", land_u0, frame.short - w, frame.short, n2, n1 * r, sign=-1)
                top_u = land_u0 - (n2 - 1) * g
                opening = frame.poly(top_u, 0.0, frame.long, frame.short)
                arrival = frame.world(max(0.0, top_u - 0.45), frame.short - w / 2)
                covered = [i for i in range(n1) if a + i * g < top_u - 1e-9]
                headroom = floor_to_floor - d["slabM"] - ((max(covered) + 1) * r if covered else 0.0)
            else:  # L_SHAPED
                for n1 in range(n - 2, 1, -1):
                    n2 = n - n1
                    if a + (n1 - 1) * g + w <= frame.long + 1e-9 and w + (n2 - 1) * g <= frame.short + 1e-9:
                        break
                flight(f"{sid}-f1", a, 0.0, w, n1, 0.0)
                cu = a + (n1 - 1) * g
                landings.append(StairLanding(id=f"{sid}-l1", polygon=[Pt(x=_r(x), y=_r(y)) for x, y in frame.poly(cu, 0.0, cu + w, w)],
                                             heightM=_r(n1 * r)))
                flight(f"{sid}-f2", cu, w, w, n2, n1 * r, along_u=False)
                top_v = w + (n2 - 1) * g
                opening = frame.poly(a, 0.0, cu + w, top_v)
                arrival = frame.world(cu + w / 2, min(frame.short, top_v + 0.45))
                headroom = None
            void_id = f"{sid}-opening"
            from shapely.geometry import Polygon

            ring = [Pt(x=_r(x), y=_r(y)) for x, y in opening]
            voids.append(Void(id=void_id, kind="STAIR_OPENING", level=lower_level + 1, polygon=ring,
                              areaM2=_r(Polygon(opening).area)))
            if a < 0.9:
                warnings.append("STAIR_APPROACH_COMPACT")
            if headroom is not None and headroom < d["minHeadroomM"] - 1e-9:
                warnings.append("STAIR_HEADROOM_BELOW_DESIGN_DEFAULT")
            stairs.append(Stair(
                id=sid, type=kind, fromLevel=lower_level, toLevel=lower_level + 1, lowerSpaceId=low.id,
                upperSpaceId=match.id, floorToFloorM=_r(floor_to_floor), riserCount=n, riserHeightM=_r(r),
                goingM=_r(g), widthM=_r(w), flights=flights, landings=landings, openingVoidId=void_id,
                arrival=Pt(x=_r(arrival[0]), y=_r(arrival[1])), headroomM=_r(headroom) if headroom is not None else None,
                source="DESIGN_INPUT" if f2f_source == "DESIGN_INPUT" else "DESIGN_DEFAULT",
                assumptions=[
                    f"Riser {r * 1000:.0f} mm from floor-to-floor {floor_to_floor:.2f} m and a {d['maxRiserM'] * 1000:.0f} mm "
                    f"design maximum; going {g * 1000:.0f} mm; width {w * 1000:.0f} mm (design defaults, not legal minimums).",
                    f"Headroom uses a {d['slabM'] * 1000:.0f} mm slab assumption; structure is not designed.",
                    "Statutory staircase dimensions are not reviewed: professional review required.",
                ],
            ))
    return stairs, voids, sorted(set(warnings))
