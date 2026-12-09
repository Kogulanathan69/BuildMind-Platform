"""Explainable architectural quality scoring V3 (Work Package 02 §2.5).

Twelve criteria, each scored 0..1 with a plain-language explanation, from the concept geometry alone (plus the
requirement outcomes and the site facts passed in). This is DESIGN quality: it is kept apart from regulatory
compliance, which is the per-rule validator's job (app.regulations.v3.validation). Weights are transparent
concept-design defaults.
"""
from __future__ import annotations

from collections import Counter

from shapely.ops import unary_union

from app.architecture.assessment import CIRCULATION_TYPES, HABITABLE, NON_ROOM_TYPES, WET, _poly, plan_metrics

QUALITY_V3_VERSION = "bm-quality/4"
SOLAR_WEIGHT = 0.06  # taken proportionally from the other criteria, and only when north is established
WEIGHTS = {
    "functionalArrangement": 0.11, "roomProportions": 0.07, "circulationEfficiency": 0.07, "privacy": 0.08,
    "furnitureUsability": 0.07, "naturalLight": 0.09, "accessibility": 0.04, "entrancePlacement": 0.05,
    "siteUtilization": 0.04, "requirementsSatisfaction": 0.13, "buildingProportions": 0.15, "corridorLength": 0.10,
}
COVERAGE_COMFORT = (0.25, 0.65)  # design-default band of footprint / envelope area (not a regulation)


def _shared(a, b) -> float:
    return a.boundary.intersection(b.boundary).length


def _compass(dx: float, dy: float, north_bearing_deg: float) -> float:
    """Compass bearing (0 = north, clockwise) of a plan direction, given the plan bearing of north."""
    from math import atan2, degrees
    return (degrees(atan2(dx, dy)) - north_bearing_deg) % 360.0


def solar_orientation(floors: list[dict], north_bearing_deg: float) -> tuple[float, str]:
    """Design-default solar orientation of the windowed habitable rooms (not a regulation).

    Near the equator the sun is high at midday and low in the east and west. A room with a window facing north or
    south scores 1.0; only east (morning sun) 0.6; only west (hot afternoon sun) 0.2. Rooms with no exterior window
    are not counted (natural light covers them). The score is the mean over the rooms that have an exterior window.
    """
    from collections import Counter as _C
    scores: list[float] = []
    facing = _C()
    for f in floors:
        walls = {w["id"]: w for w in f["walls"]}
        owners = _C(wid for r in f["rooms"] for wid in r["wallIds"])
        windowed = {o["wallId"] for o in f["openings"] if o["type"] == "window"}
        for r in f["rooms"]:
            if r["type"] not in HABITABLE:
                continue
            pts = [(p["x"], p["y"]) for p in r["polygon"]]
            cx, cy = sum(x for x, _ in pts) / len(pts), sum(y for _, y in pts) / len(pts)
            sides: set[str] = set()
            for wid in r["wallIds"]:
                if wid not in windowed or owners[wid] != 1 or wid not in walls:
                    continue
                w = walls[wid]
                sx, sy, ex, ey = w["start"]["x"], w["start"]["y"], w["end"]["x"], w["end"]["y"]
                nx, ny = ey - sy, -(ex - sx)
                if nx * ((sx + ex) / 2 - cx) + ny * ((sy + ey) / 2 - cy) < 0:
                    nx, ny = -nx, -ny
                bearing = _compass(nx, ny, north_bearing_deg)
                sides.add("east" if 45 <= bearing < 135 else "south" if 135 <= bearing < 225
                          else "west" if 225 <= bearing < 315 else "north")
            if not sides:
                continue
            for side in sides:
                facing[side] += 1
            scores.append(1.0 if sides & {"north", "south"} else 0.6 if sides == {"east"} else 0.2)
    if not scores:
        return 1.0, "No habitable room has an exterior window to assess; neutral."
    detail = ", ".join(f"{facing[k]} {k}" for k in ("north", "south", "east", "west") if facing[k])
    return sum(scores) / len(scores), (f"{len(scores)} windowed habitable rooms; window walls face {detail}. "
                                       "Design default for a low-latitude site, not a regulation.")


def score(floors: list[dict], *, furniture_missing: int, furniture_required: int, requirements_score: float,
          entrance_road_facing: bool | None, envelope_area_m2: float | None, footprint: str,
          north_bearing_deg: float | None = None) -> dict:
    geometry = {"floors": floors}
    metrics = plan_metrics(geometry)
    notes: dict[str, str] = {}
    s: dict[str, float] = {}

    kitchen_ok = kitchens = wet = wet_ok = beds = beds_bath = 0
    lit = habitable = dual = elongated = rooms = 0
    beds_day = 0
    for f in floors:
        polys = {r["id"]: (_poly(r["polygon"]), r) for r in f["rooms"]}
        windows = Counter(o["wallId"] for o in f["openings"] if o["type"] == "window")
        for rid, (p, r) in polys.items():
            t = r["type"]
            near = [o["type"] for oid, (q, o) in polys.items() if oid != rid and _shared(p, q) >= 0.6]
            if t == "kitchen":
                kitchens += 1
                kitchen_ok += 1 if {"diningRoom", "livingRoom"} & set(near) else 0
            if t in WET:
                wet += 1
                wet_ok += 1 if set(near) & WET else 0
            if t == "bedroom":
                beds += 1
                beds_bath += 1 if "bathroom" in near or any(
                    "bathroom" == o["type"] for _, (q, o) in polys.items() if _shared(p, q) >= 0.6) else 0
                beds_day += 1 if set(near) & {"livingRoom", "diningRoom", "kitchen", "veranda"} else 0
            if t in HABITABLE:
                habitable += 1
                walls_lit = sum(1 for w in r["wallIds"] if windows[w])
                lit += 1 if walls_lit else 0
                dual += 1 if walls_lit >= 2 else 0
            if t not in NON_ROOM_TYPES:
                rooms += 1
                x0, y0, x1, y1 = p.bounds
                a, b = sorted((x1 - x0, y1 - y0))
                elongated += 1 if a > 0 and b / a > 2.0 else 0
    parts = [kitchen_ok / kitchens if kitchens else 1.0, wet_ok / wet if wet else 1.0,
             beds_bath / beds if beds else 1.0]
    s["functionalArrangement"] = sum(parts) / len(parts)
    notes["functionalArrangement"] = (f"{kitchen_ok}/{kitchens} kitchens next to dining or living; {wet_ok}/{wet} wet rooms "
                                      f"grouped; {beds_bath}/{beds} bedrooms next to a bathroom.")
    s["roomProportions"] = 1.0 - elongated / rooms if rooms else 1.0
    notes["roomProportions"] = f"{elongated} of {rooms} rooms are longer than twice their width."
    share = metrics.circulation_share
    s["circulationEfficiency"] = max(0.0, min(1.0, 1.0 - max(0.0, share - 0.10) / 0.15))
    notes["circulationEfficiency"] = f"Circulation is {share:.0%} of the gross floor area."
    s["privacy"] = 1.0 - beds_day / beds if beds else 1.0
    notes["privacy"] = f"{beds - beds_day} of {beds} bedrooms are separated from day rooms by walls of other spaces."
    s["furnitureUsability"] = 1.0 - (furniture_missing / furniture_required if furniture_required else 0.0)
    notes["furnitureUsability"] = f"{furniture_required - furniture_missing} of {furniture_required} required furniture items fit with clearances."
    light = lit / habitable if habitable else 1.0
    s["naturalLight"] = min(1.0, 0.8 * light + 0.2 * (dual / habitable if habitable else 0.0))
    notes["naturalLight"] = f"{lit}/{habitable} habitable rooms have a window; {dual} have windows on two walls."
    ground = next((f for f in floors if f["level"] == 0), floors[0])
    gtypes = {r["type"] for r in ground["rooms"]}
    narrow = sum(1 for f in floors for o in f["openings"] if o["type"] == "door" and o["width"] < 0.8 - 1e-9)
    doors = sum(1 for f in floors for o in f["openings"] if o["type"] == "door")
    s["accessibility"] = 0.5 * (1.0 if {"bedroom", "bathroom"} <= gtypes else 0.0) + 0.5 * (1.0 - narrow / doors if doors else 1.0)
    notes["accessibility"] = (("A bedroom and bathroom are on the ground floor; " if {"bedroom", "bathroom"} <= gtypes
                               else "No ground-floor bedroom with bathroom; ") + f"{narrow} of {doors} doors are under 0.8 m.")
    s["entrancePlacement"] = 1.0 if entrance_road_facing else 0.5 if entrance_road_facing is None else 0.2
    notes["entrancePlacement"] = {True: "The entrance faces the confirmed road frontage.",
                                  None: "No confirmed road frontage; entrance orientation not assessed.",
                                  False: "The entrance does not face the road frontage."}[entrance_road_facing]
    if envelope_area_m2:
        ratio = metrics.footprintM2 / envelope_area_m2
        lo, hi = COVERAGE_COMFORT
        s["siteUtilization"] = 1.0 if lo <= ratio <= hi else max(0.0, 1.0 - (lo - ratio if ratio < lo else ratio - hi) * 2)
        notes["siteUtilization"] = f"The footprint uses {ratio:.0%} of the buildable envelope."
    else:
        s["siteUtilization"] = 0.5
        notes["siteUtilization"] = "Buildable envelope area unknown."
    x0, y0, x1, y1 = unary_union([_poly(r["polygon"]) for r in ground["rooms"]]).bounds
    short, long_ = sorted((x1 - x0, y1 - y0))
    ratio = long_ / short if short > 0 else 1.0
    s["buildingProportions"] = max(0.0, min(1.0, 1.0 - (ratio - 1.5) / 1.2))
    notes["buildingProportions"] = f"The building is {long_:.1f} m by {short:.1f} m ({ratio:.1f} to 1)."
    longest = 0.0
    for room in ground["rooms"]:
        if room["type"] in CIRCULATION_TYPES:
            # walking length of the strip (also right for L and U corridors): solve area = w*L, perimeter = 2(w+L)
            shape = _poly(room["polygon"])
            half = shape.length / 2
            longest = max(longest, (half + max(0.0, half * half - 4 * shape.area) ** 0.5) / 2)
    run = longest / long_ if long_ > 0 else 0.0
    s["corridorLength"] = max(0.0, min(1.0, 1.0 - (run - 0.6) / 0.4))
    notes["corridorLength"] = (f"The longest corridor runs {longest:.1f} m, {run:.0%} of the building length."
                               if longest else "There is no corridor.")
    s["requirementsSatisfaction"] = requirements_score
    notes["requirementsSatisfaction"] = f"Weighted requirement satisfaction {requirements_score:.0%}."
    weights = {k: WEIGHTS[k] for k in s}
    if north_bearing_deg is not None:
        s["solarOrientation"], notes["solarOrientation"] = solar_orientation(floors, north_bearing_deg)
        scale = 1.0 - SOLAR_WEIGHT
        weights = {k: round(w * scale, 4) for k, w in weights.items()}
        weights["solarOrientation"] = SOLAR_WEIGHT
    total = sum(weights[k] * v for k, v in s.items())
    return {"version": QUALITY_V3_VERSION, "total": round(total, 4),
            "criteria": [{"criterion": k, "score": round(v, 4), "weight": weights[k], "explanation": notes[k]} for k, v in s.items()],
            "separateFromRegulatoryCompliance": True}

