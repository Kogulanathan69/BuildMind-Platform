"""Furniture and fixtures V3: functional placement and independent clearance validation (Work Package 04).

Placement (``furnish_v3``) extends the concept library with dining chairs, a desk chair and kitchen sink/stove on
the counter, and keeps TALL items (wardrobe, refrigerator, storage) away from windows. It searches wall-hugging
positions deterministically and takes the first valid one, so a blocked position is automatically replaced by an
alternative when one exists.

Validation (``validate_furniture``) reads only the bm-geometry document and checks, per room:
  containment · furniture overlap · door swing collisions · blocked door approaches · window obstruction ·
  use-zone clearance (beds, sofa, toilet, basin, shower, counter, desk...) · REACHABILITY: every use zone must be
  reachable from a door of the room through free floor at least ``PASSAGE_M`` wide (obstructed circulation,
  bedroom access, bathroom fixture usability, kitchen working space).
All clearances are concept-design defaults, not ergonomic or legal certification.
"""
from __future__ import annotations

from app.geometry.opening_span import axis_interval
from app.architecture.furniture import ITEMS, FurnitureItem, _overlap, furnish
from app.architecture.planner import Rect

FURNITURE_V3_VERSION = "bm-furniture/3"
PASSAGE_M = 0.6
TOL = 2e-3  # coordinates are rounded to millimetres
TALL = frozenset({"wardrobe", "refrigerator", "storage"})
ON_COUNTER = frozenset({"sink", "stove"})
USE_ZONE_M = {  # depth of the free strip in front of an item that its use needs (design defaults)
    "doubleBed": 0.6, "singleBed": 0.6, "sofa": 0.6, "diningTable": 0.0, "kitchenCounter": 0.9, "toilet": 0.6,
    "washbasin": 0.6, "shower": 0.6, "desk": 0.0, "wardrobe": 0.6, "refrigerator": 0.9, "washingMachine": 0.6,
    "storage": 0.6, "deskChair": 0.0, "diningChair": 0.0, "tvUnit": 0.0, "coffeeTable": 0.0, "bedsideTable": 0.0,
    "car": 0.6,
}
CHAIR = (0.45, 0.45)


def _window_zones(room: Rect, windows: list[tuple[Rect, str]]) -> list[Rect]:
    """0.6 m deep strip inside the room in front of each window (tall items must not stand there)."""
    zones = []
    for span, _ in windows:
        if span.y0 == span.y1:  # horizontal wall
            y = span.y0
            zones.append(Rect(span.x0, y, span.x1, y + 0.6) if room.y0 >= y - 1e-6 else Rect(span.x0, y - 0.6, span.x1, y))
        else:
            x = span.x0
            zones.append(Rect(x, span.y0, x + 0.6, span.y1) if room.x0 >= x - 1e-6 else Rect(x - 0.6, span.y0, x, span.y1))
    return zones


def furnish_v3(room_type: str, room: Rect, wall_half: float, blocked: list[Rect], master: bool,
               windows: list[tuple[Rect, str]] = ()) -> tuple[list[FurnitureItem], list[str]]:
    zones = _window_zones(room, list(windows))
    items, missing = furnish(room_type, room, wall_half, blocked, master, tall_blocked=zones, tall=TALL)
    clear = Rect(room.x0 + wall_half, room.y0 + wall_half, room.x1 - wall_half, room.y1 - wall_half)
    out = list(items)
    for it in items:
        if it.kind == "diningTable":
            out += _chairs(it.rect, clear, blocked, out)
        elif it.kind == "desk":
            out += _desk_chair(it.rect, clear, blocked, out)
        elif it.kind == "kitchenCounter":
            out += _on_counter(it.rect)
    return out, missing


def _free(r: Rect, clear: Rect, blocked: list[Rect], items: list[FurnitureItem], skip: Rect | None = None) -> bool:
    inside = r.x0 >= clear.x0 - 1e-6 and r.x1 <= clear.x1 + 1e-6 and r.y0 >= clear.y0 - 1e-6 and r.y1 <= clear.y1 + 1e-6
    return inside and not any(_overlap(r, b) for b in blocked) and not any(
        it.rect != skip and _overlap(r, it.rect) for it in items)


def _chairs(t: Rect, clear: Rect, blocked, items) -> list[FurnitureItem]:
    w, d = CHAIR
    long_x = t.w >= t.d
    out: list[FurnitureItem] = []
    n = max(1, int((t.w if long_x else t.d) // 0.6))
    for side in (0, 1):
        for i in range(n):
            if long_x:
                cx = t.x0 + (i + 0.5) * t.w / n
                r = Rect(round(cx - w / 2, 3), round(t.y0 - d, 3), round(cx + w / 2, 3), t.y0) if side == 0 else \
                    Rect(round(cx - w / 2, 3), t.y1, round(cx + w / 2, 3), round(t.y1 + d, 3))
            else:
                cy = t.y0 + (i + 0.5) * t.d / n
                r = Rect(round(t.x0 - d, 3), round(cy - w / 2, 3), t.x0, round(cy + w / 2, 3)) if side == 0 else \
                    Rect(t.x1, round(cy - w / 2, 3), round(t.x1 + d, 3), round(cy + w / 2, 3))
            if _free(r, clear, blocked, items + out, skip=t):
                out.append(FurnitureItem("diningChair", r))
    return out


def _desk_chair(desk: Rect, clear: Rect, blocked, items) -> list[FurnitureItem]:
    w, d = CHAIR
    cx, cy = (desk.x0 + desk.x1) / 2, (desk.y0 + desk.y1) / 2
    for r in (Rect(round(cx - w / 2, 3), desk.y1, round(cx + w / 2, 3), round(desk.y1 + d, 3)),
              Rect(round(cx - w / 2, 3), round(desk.y0 - d, 3), round(cx + w / 2, 3), desk.y0),
              Rect(desk.x1, round(cy - w / 2, 3), round(desk.x1 + d, 3), round(cy + w / 2, 3)),
              Rect(round(desk.x0 - d, 3), round(cy - w / 2, 3), desk.x0, round(cy + w / 2, 3))):
        if _free(r, clear, blocked, items, skip=desk):
            return [FurnitureItem("deskChair", r)]
    return []


def _on_counter(c: Rect) -> list[FurnitureItem]:
    """Sink and stove sit on the counter run (shown on plan; they are part of the counter, not extra floor items)."""
    out = []
    long_x = c.w >= c.d
    for kind, at in (("sink", 0.25), ("stove", 0.75)):
        w, d = ITEMS[kind]
        if long_x and c.w >= 1.6:
            x = c.x0 + c.w * at - w / 2
            out.append(FurnitureItem(kind, Rect(round(x, 3), c.y0, round(x + w, 3), round(c.y0 + min(d, c.d), 3))))
        elif not long_x and c.d >= 1.6:
            y = c.y0 + c.d * at - w / 2
            out.append(FurnitureItem(kind, Rect(c.x0, round(y, 3), round(c.x0 + min(d, c.w), 3), round(y + w, 3))))
    return out


# ------------------------------------------------------------------------------------------------ validation
def _box(f) -> "object":
    from shapely.geometry import box

    return box(f["x0"], f["y0"], f["x1"], f["y1"])


def _use_zone(item: dict, clear):
    """Free strip on the most open side of the item (the side its use faces)."""
    from shapely.geometry import box

    depth = USE_ZONE_M.get(item["item"], 0.0)
    if depth <= 0:
        return None
    x0, y0, x1, y1 = item["x0"], item["y0"], item["x1"], item["y1"]
    sides = [box(x0, y1, x1, y1 + depth), box(x0, y0 - depth, x1, y0), box(x1, y0, x1 + depth, y1), box(x0 - depth, y0, x0, y1)]
    inside = [s for s in sides if clear.buffer(TOL).contains(s)]
    return inside


def _door_zones(floor: dict, walls: dict, space: dict):
    """(swing square inside this space or None, approach strip on this space's side) for each door of the space."""
    from shapely.geometry import Polygon, box

    poly = Polygon([(p["x"], p["y"]) for p in space["polygon"]])
    out = []
    for o in floor["openings"]:
        if o["kind"] != "door" or o["wallId"] not in space["wallIds"]:
            continue
        w = walls[o["wallId"]]
        sx, sy, ex, ey = w["start"]["x"], w["start"]["y"], w["end"]["x"], w["end"]["y"]
        horizontal = abs(sy - ey) < 1e-9
        lo, hi = axis_interval((sx, sy), (ex, ey), o["offsetM"], o["widthM"])  # offset runs from wall.start
        swings_here = bool(o["swing"]) and o["swing"]["intoSpaceId"] == space["id"]
        depth = o["widthM"] if swings_here else PASSAGE_M
        if horizontal:
            up = poly.centroid.y > sy
            zone = box(lo, sy, hi, sy + depth) if up else box(lo, sy - depth, hi, sy)
        else:
            right = poly.centroid.x > sx
            zone = box(sx, lo, sx + depth, hi) if right else box(sx - depth, lo, sx, hi)
        out.append((o["id"], zone.intersection(poly), swings_here))
    return out


def validate_furniture(doc: dict) -> dict:
    """Deterministic furniture/fixture checks on a bm-geometry/3.x document."""
    from shapely.geometry import LineString, Polygon, box
    from shapely.ops import unary_union

    issues: list[dict] = []

    def issue(code, space, item=None, detail=""):
        issues.append({"code": code, "spaceId": space["id"], "spaceName": space["name"], "item": item, "detail": detail})

    for floor in doc["floors"]:
        walls = {w["id"]: w for w in floor["walls"]}
        items_by_space: dict[str, list[dict]] = {}
        for f in floor["furniture"]:
            items_by_space.setdefault(f["spaceId"], []).append(f)
        for space in floor["spaces"]:
            items = items_by_space.get(space["id"], [])
            if space["category"] != "ROOM":
                for f in items:
                    issue("FURNITURE_IN_CIRCULATION", space, f["item"], "Circulation and stairs must stay clear.")
                continue
            if not items:
                continue
            poly = Polygon([(p["x"], p["y"]) for p in space["polygon"]])
            half = min((walls[w]["thicknessM"] for w in space["wallIds"] if w in walls), default=0.115) / 2
            faces = unary_union([LineString([(walls[w]["start"]["x"], walls[w]["start"]["y"]),
                                             (walls[w]["end"]["x"], walls[w]["end"]["y"])]).buffer(walls[w]["thicknessM"] / 2, cap_style="flat")
                                 for w in space["wallIds"] if w in walls])
            clear = poly.difference(faces)
            floor_items = [f for f in items if f["item"] not in ON_COUNTER]
            for f in items:
                if not clear.buffer(TOL).contains(_box(f)):
                    issue("FURNITURE_OUTSIDE_ROOM", space, f["item"])
            for i, a in enumerate(floor_items):
                for b in floor_items[i + 1:]:
                    if _box(a).intersection(_box(b)).area > 1e-6:
                        issue("FURNITURE_OVERLAP", space, a["item"], f"overlaps {b['item']}")
            doors = _door_zones(floor, walls, space)
            for door_id, zone, swings_here in doors:
                for f in floor_items:
                    if _box(f).intersection(zone).area > 1e-6:
                        issue("DOOR_SWING_COLLISION" if swings_here else "DOOR_APPROACH_BLOCKED", space, f["item"], door_id)
            for o in floor["openings"]:
                if o["kind"] != "window" or o["wallId"] not in space["wallIds"]:
                    continue
                w = walls[o["wallId"]]
                line = LineString([(w["start"]["x"], w["start"]["y"]), (w["end"]["x"], w["end"]["y"])])
                span = line.interpolate(o["offsetM"]), line.interpolate(o["offsetM"] + o["widthM"])
                band = LineString([span[0], span[1]]).buffer(half + 0.3, cap_style="flat")
                for f in floor_items:
                    if f["item"] in TALL and _box(f).intersection(band).area > 1e-6:
                        issue("WINDOW_OBSTRUCTED", space, f["item"], o["id"])
            # Reachability: free floor, opened by a 0.6 m passage, from any door to each item's use zone.
            free = clear.difference(unary_union([_box(f) for f in floor_items]))
            passage = free.buffer(-PASSAGE_M / 2 + 1e-6, join_style="mitre").buffer(PASSAGE_M / 2 - 1e-6, join_style="mitre")
            parts = list(getattr(passage, "geoms", [passage]))
            reach = unary_union([p for p in parts if any(p.intersects(z) for _, z, _s in doors)]) if doors else passage
            for f in floor_items:
                zones = _use_zone(f, clear)
                if zones is None:
                    continue
                if not zones:
                    issue(_clearance_code(f["item"]), space, f["item"], "No free use zone in front of the item.")
                    continue
                usable = [z for z in zones if z.difference(unary_union([_box(o) for o in floor_items if o is not f])).area
                          >= z.area * 0.75]
                if not usable:
                    issue(_clearance_code(f["item"]), space, f["item"], "Use zone is occupied by other furniture.")
                elif not any(reach.intersects(z) for z in usable):
                    issue("ACCESS_OBSTRUCTED", space, f["item"], "Not reachable from the door through a 0.6 m passage.")
    counts: dict[str, int] = {}
    for i in issues:
        counts[i["code"]] = counts.get(i["code"], 0) + 1
    return {"version": FURNITURE_V3_VERSION, "passed": not issues, "issues": issues, "counts": counts,
            "assumption": "Clearances are concept-design defaults (passage 0.6 m, counter front 0.9 m); not ergonomic "
                          "or legal certification."}


def _clearance_code(kind: str) -> str:
    if kind in ("toilet", "washbasin", "shower"):
        return "BATHROOM_FIXTURE_UNUSABLE"
    if kind in ("kitchenCounter", "refrigerator"):
        return "KITCHEN_WORKSPACE_INSUFFICIENT"
    if kind in ("doubleBed", "singleBed"):
        return "BED_ACCESS_INSUFFICIENT"
    return "FURNITURE_ACCESS_CLEARANCE_MISSING"
