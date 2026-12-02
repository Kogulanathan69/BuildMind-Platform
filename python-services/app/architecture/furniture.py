"""Concept furniture and fixture library with placement, containment and collision checks.

Items use real plan dimensions (metres). Placement is deterministic: each item tries wall-hugging positions in a
fixed order and takes the first one inside the room's clear interior that avoids door swings and other items.
These layouts show usability for concept review only; they are not ergonomic or legal certification.
"""
from dataclasses import dataclass

from app.architecture.planner import Rect

FURNITURE_LIBRARY_VERSION = "bm-furniture/1"

# kind: (width, depth). Depth is the side that sits against a wall.
ITEMS: dict[str, tuple[float, float]] = {
    "doubleBed": (1.5, 2.0), "singleBed": (1.0, 2.0), "wardrobe": (1.2, 0.6), "bedsideTable": (0.45, 0.45),
    "sofa": (2.1, 0.9), "coffeeTable": (1.0, 0.5), "tvUnit": (1.6, 0.4),
    "diningTable": (1.6, 0.9), "kitchenCounter": (2.0, 0.6), "sink": (0.8, 0.5), "stove": (0.6, 0.6),
    "refrigerator": (0.7, 0.7), "toilet": (0.4, 0.7), "washbasin": (0.5, 0.4), "shower": (0.9, 0.9),
    "desk": (1.2, 0.6), "storage": (1.0, 0.4), "car": (1.8, 4.5), "washingMachine": (0.6, 0.6),
}
ROOM_SETS: dict[str, tuple[tuple[str, bool], ...]] = {  # (item, required)
    "bedroom": (("bed", True), ("wardrobe", True), ("bedsideTable", False)),
    "livingRoom": (("sofa", True), ("coffeeTable", False), ("tvUnit", False)),
    "diningRoom": (("diningTable", True),),
    "kitchen": (("kitchenCounter", True), ("refrigerator", True)),
    "bathroom": (("toilet", True), ("washbasin", True), ("shower", False)),
    "study": (("desk", True), ("storage", False)),
    "utility": (("washingMachine", True),),
    "storeRoom": (("storage", True),),
    "garage": (("car", True),),
}


@dataclass(frozen=True)
class FurnitureItem:
    kind: str
    rect: Rect  # axis-aligned plan footprint


def _overlap(a: Rect, b: Rect, gap: float = 0.0) -> bool:
    return a.x0 < b.x1 + gap and b.x0 < a.x1 + gap and a.y0 < b.y1 + gap and b.y0 < a.y1 + gap


def _candidates(clear: Rect, w: float, d: float):
    """Positions hugging each wall (both orientations), corners first."""
    for (iw, idp) in ((w, d), (d, w)):
        if iw > clear.w + 1e-9 or idp > clear.d + 1e-9:
            continue
        xs = (clear.x0, clear.x1 - iw, clear.x0 + (clear.w - iw) / 2)
        ys = (clear.y0, clear.y1 - idp, clear.y0 + (clear.d - idp) / 2)
        for x in xs:
            for y in ys:
                r = Rect(round(x, 3), round(y, 3), round(x + iw, 3), round(y + idp, 3))
                touches_wall = abs(r.x0 - clear.x0) < 2e-3 or abs(r.x1 - clear.x1) < 2e-3 or abs(r.y0 - clear.y0) < 2e-3 or abs(r.y1 - clear.y1) < 2e-3
                if touches_wall:
                    yield r


def furnish(room_type: str, room: Rect, wall_half: float, blocked: list[Rect], master: bool = False,
            tall_blocked: list[Rect] = (), tall: frozenset[str] = frozenset()) -> tuple[list[FurnitureItem], list[str]]:
    clear = Rect(room.x0 + wall_half, room.y0 + wall_half, room.x1 - wall_half, room.y1 - wall_half)
    items: list[FurnitureItem] = []
    missing: list[str] = []
    for kind, required in ROOM_SETS.get(room_type, ()):
        if kind == "bed":
            kind = "doubleBed" if master or min(clear.w, clear.d) >= 2.9 else "singleBed"
        w, d = ITEMS[kind]
        clearance = 0.6 if kind in ("doubleBed", "singleBed", "sofa", "diningTable", "kitchenCounter", "toilet") else 0.0
        chosen = None
        for r in _candidates(clear, w, d):
            if any(_overlap(r, b) for b in blocked) or any(_overlap(r, it.rect, 0.05) for it in items):
                continue
            if kind in tall and any(_overlap(r, b) for b in tall_blocked):
                continue
            if clearance and not _has_access(r, clear, clearance, blocked + [it.rect for it in items]):
                continue
            chosen = r
            break
        if chosen is None:
            if required:
                missing.append(kind)
            continue
        items.append(FurnitureItem(kind, chosen))
    return items, missing


def _has_access(r: Rect, clear: Rect, clearance: float, others: list[Rect]) -> bool:
    """At least one free strip of `clearance` along a side of the item, inside the room."""
    strips = (
        Rect(r.x0, r.y1, r.x1, r.y1 + clearance), Rect(r.x0, r.y0 - clearance, r.x1, r.y0),
        Rect(r.x1, r.y0, r.x1 + clearance, r.y1), Rect(r.x0 - clearance, r.y0, r.x0, r.y1),
    )
    for s in strips:
        inside = s.x0 >= clear.x0 - 2e-3 and s.x1 <= clear.x1 + 2e-3 and s.y0 >= clear.y0 - 2e-3 and s.y1 <= clear.y1 + 2e-3
        if inside and not any(_overlap(s, o) for o in others):
            return True
    return False
