"""Re-canonicalise a floor after an edit (architectural plans with shared walls).

Rebuilds the wall network from the edited room rectangles with the same rules as generation (split at
junctions, shared once, exterior/interior thickness), keeps wall ids where a segment is unchanged, re-attaches
every opening to the new segment under its original position, then re-checks overlaps, swings and circulation.
Returns (floor, problems); any problem means the edit must be rejected.
"""
from uuid import UUID, uuid5

from app.architecture.assessment import circulation_problems
from app.architecture.planner import FloorLayout, PlacedSpace, Rect
from app.architecture.program import DesignDefaults
from app.architecture.walls import build_walls
from app.geometry.opening_span import axis_interval

_NS = UUID("3c1f6d2a-8e47-4b0a-9a65-2f0d7c9e1b34")
EPS = 1e-6


def _rect(room: dict) -> Rect | None:
    xs = sorted({round(p["x"], 6) for p in room["polygon"]})
    ys = sorted({round(p["y"], 6) for p in room["polygon"]})
    if len(xs) != 2 or len(ys) != 2 or len(room["polygon"]) != 5:
        return None
    return Rect(xs[0], ys[0], xs[1], ys[1])


def has_shared_walls(floor: dict) -> bool:
    seen: set[str] = set()
    for room in floor["rooms"]:
        for wid in room["wallIds"]:
            if wid in seen:
                return True
            seen.add(wid)
    return False


def normalize_floor(floor: dict, defaults: DesignDefaults = DesignDefaults()) -> tuple[dict, list[str]]:
    rects = {r["id"]: _rect(r) for r in floor["rooms"]}
    if any(r is None for r in rects.values()):
        return floor, ["NORMALIZE_NON_RECTANGULAR_ROOM"]
    items = list(rects.items())
    for i, (_, a) in enumerate(items):
        for _, b in items[i + 1:]:
            if min(a.x1, b.x1) - max(a.x0, b.x0) > 1e-3 and min(a.y1, b.y1) - max(a.y0, b.y0) > 1e-3:
                return floor, ["ROOMS_OVERLAP"]
    spaces = tuple(PlacedSpace(rid, next(r["type"] for r in floor["rooms"] if r["id"] == rid), rect, "south")
                   for rid, rect in items)
    xs = [r.x0 for r in rects.values()] + [r.x1 for r in rects.values()]
    ys = [r.y0 for r in rects.values()] + [r.y1 for r in rects.values()]
    layout = FloorLayout(floor["level"], spaces, Rect(min(xs), min(ys), max(xs), max(ys)))
    segments = build_walls(layout)
    old = {(round(w["start"]["x"], 4), round(w["start"]["y"], 4), round(w["end"]["x"], 4), round(w["end"]["y"], 4)): w["id"]
           for w in floor["walls"]}
    walls = []
    for s in segments:
        key = (round(s.start[0], 4), round(s.start[1], 4), round(s.end[0], 4), round(s.end[1], 4))
        wid = old.get(key) or str(uuid5(_NS, f"{floor['id']}|{key}"))
        walls.append({"id": wid, "start": {"x": s.start[0], "y": s.start[1]}, "end": {"x": s.end[0], "y": s.end[1]},
                      "thickness": defaults.exteriorWallM if s.exterior else defaults.interiorWallM, "_rooms": s.rooms})
    by_id = {w["id"]: w for w in floor["walls"]}
    problems: list[str] = []
    openings = []
    for o in floor["openings"]:
        w = by_id.get(o["wallId"])
        if not w:
            problems.append("OPENING_WALL_MISSING")
            continue
        horizontal = abs(w["start"]["y"] - w["end"]["y"]) < EPS
        # offset runs from wall.start; on a wall stored end-to-start the opening's low coordinate is start - offset - width
        lo, hi = axis_interval((w["start"]["x"], w["start"]["y"]), (w["end"]["x"], w["end"]["y"]), o["offset"], o["width"])
        a = (lo, w["start"]["y"]) if horizontal else (w["start"]["x"], lo)
        host = next((n for n in walls if (abs(n["start"]["y"] - n["end"]["y"]) < EPS) == horizontal
                     and (abs(n["start"]["y"] - a[1]) < EPS if horizontal else abs(n["start"]["x"] - a[0]) < EPS)
                     and (n["start"]["x"] - EPS <= a[0] and a[0] + o["width"] <= n["end"]["x"] + EPS if horizontal
                          else n["start"]["y"] - EPS <= a[1] and a[1] + o["width"] <= n["end"]["y"] + EPS)), None)
        if host is None:
            # Recalculate: slide the opening onto the nearest segment between the same spaces that can take it.
            sides = frozenset(r["id"] for r in floor["rooms"] if o["wallId"] in r["wallIds"])
            centre = (a[0] + (o["width"] / 2 if horizontal else 0), a[1] + (0 if horizontal else o["width"] / 2))
            fits = [n for n in walls if n["_rooms"] == sides
                    and (abs(n["end"]["x"] - n["start"]["x"]) + abs(n["end"]["y"] - n["start"]["y"])) >= o["width"] + 0.3 - EPS]
            if not fits:
                problems.append("OPENING_NO_LONGER_FITS_WALL")
                continue
            def gap(n):
                mx = (n["start"]["x"] + n["end"]["x"]) / 2
                my = (n["start"]["y"] + n["end"]["y"]) / 2
                return abs(mx - centre[0]) + abs(my - centre[1])
            host = min(fits, key=gap)
            n_len = abs(host["end"]["x"] - host["start"]["x"]) + abs(host["end"]["y"] - host["start"]["y"])
            along = (centre[0] - host["start"]["x"]) if abs(host["start"]["y"] - host["end"]["y"]) < EPS else (centre[1] - host["start"]["y"])
            offset = min(max(along - o["width"] / 2, 0.15), n_len - o["width"] - 0.15)
            openings.append({**o, "wallId": host["id"], "offset": round(offset, 6)})
            continue
        s0 = host["start"]["x"] if horizontal else host["start"]["y"]
        e0 = host["end"]["x"] if horizontal else host["end"]["y"]
        low = a[0] if horizontal else a[1]
        offset = (low - s0) if e0 >= s0 else (s0 - (low + o["width"]))  # measured from the host's own start
        openings.append({**o, "wallId": host["id"], "offset": round(offset, 6)})
    rooms = [{**r, "wallIds": [w["id"] for w in walls if r["id"] in w["_rooms"]]} for r in floor["rooms"]]
    for w in walls:
        del w["_rooms"]
    out = {**floor, "rooms": rooms, "walls": walls, "openings": openings}
    return out, sorted(set(problems))


def normalize_geometry(geometry: dict, changed_floor_ids: set[str] | None = None) -> tuple[dict, list[str]]:
    floors, problems = [], []
    for floor in geometry["floors"]:
        if changed_floor_ids is None or floor["id"] in changed_floor_ids:
            floor, p = normalize_floor(floor)
            problems += p
        floors.append(floor)
    out = {**geometry, "floors": floors}
    if not problems:
        blocking, _ = circulation_problems(out)
        problems += blocking
    return out, sorted(set(problems))
