"""Doors and windows for the banded planner.

Door swing convention (derivable from the 0.1-draft contract, used identically by the renderer and reports):
  * the leaf hinges at the opening START (wall start + offset) and its length equals the opening width;
  * it swings into the room it serves: the non-circulation side; between two rooms, the larger room;
    an exterior door swings into the building.
Sizes are concept-design preferences (OPENING_DIMENSIONS_DESIGN_PREFERENCE), not regulatory minimums.
"""
from dataclasses import dataclass

from app.architecture.planner import FloorLayout, PlacedSpace, Rect
from app.architecture.walls import WallSegment

DOOR_WIDTH_M = {"bathroom": 0.75, "storeRoom": 0.75, "utility": 0.8, "staircase": 1.0, "garage": 2.4}
DEFAULT_DOOR_M = 0.9
ENTRANCE_DOOR_M = 1.0
WINDOW_WIDTH_M = {
    "livingRoom": 1.8, "bedroom": 1.5, "diningRoom": 1.5, "kitchen": 1.2, "study": 1.2,
    "bathroom": 0.6, "utility": 0.6, "veranda": 0.0, "garage": 0.0,
}
END_CLEAR_M = 0.15
CIRCULATION = frozenset({"hallway"})
# Zoned layouts: what each room may be entered from, in order of preference. Nobody enters a bedroom or a
# bathroom from the kitchen, and no room is entered through a bedroom or a bathroom (except its own en-suite).
ZONED_ACCESS = {
    "bedroom": ("hallway", "livingRoom", "diningRoom"),
    "study": ("hallway", "livingRoom", "diningRoom"),
    "bathroom": ("hallway", "livingRoom", "diningRoom"),
    "staircase": ("hallway", "livingRoom", "diningRoom"),
    "balcony": ("hallway", "livingRoom"),
    "hallway": ("livingRoom", "diningRoom"),
    "diningRoom": ("livingRoom", "hallway"),
    "kitchen": ("diningRoom", "livingRoom", "hallway"),
    "utility": ("kitchen", "hallway", "diningRoom", "livingRoom"),
    "storeRoom": ("kitchen", "hallway", "diningRoom", "livingRoom"),
    "garage": ("livingRoom", "kitchen", "utility", "hallway"),
    "veranda": ("livingRoom", "diningRoom"),
}


@dataclass(frozen=True)
class PlannedOpening:
    kind: str  # "door" | "window"
    wall: int  # index into the wall list
    offset: float
    width: float
    serves: str  # room key the door swings into / the window lights
    connects: tuple[str, ...]  # room keys on both sides (one for exterior)


def swing_target(wall: WallSegment, spaces: dict[str, PlacedSpace]) -> str:
    keys = sorted(wall.rooms)
    if len(keys) == 1:
        return keys[0]
    rooms = [spaces[k] for k in keys]
    non_circ = [r for r in rooms if r.room_type not in CIRCULATION]
    if len(non_circ) == 1:
        return non_circ[0].key
    return max(rooms, key=lambda r: (r.area, r.key)).key


def _place(wall: WallSegment, width: float, where: str) -> float | None:
    usable = wall.length - 2 * END_CLEAR_M
    if usable + 1e-9 < width:
        if where == "middle" and wall.length - 0.2 + 1e-9 >= width:  # short end walls: 0.1 m nibs
            return round((wall.length - width) / 2, 3)
        return None
    if where == "start":
        return round(END_CLEAR_M, 3)
    if where == "end":
        return round(wall.length - END_CLEAR_M - width, 3)
    return round((wall.length - width) / 2, 3)


def _free(existing: list[PlannedOpening], wall: int, offset: float, width: float) -> bool:
    return all(
        o.wall != wall or offset + width + 0.1 <= o.offset or o.offset + o.width + 0.1 <= offset
        for o in existing
    )


def plan_openings(layout: FloorLayout, walls: list[WallSegment], ground: bool,
                  min_door_m: float = 0.0) -> tuple[list[PlannedOpening], list[str]]:
    spaces = {s.key: s for s in layout.spaces}
    openings: list[PlannedOpening] = []
    problems: list[str] = []

    corridor_keys = {s.key for s in layout.spaces if s.room_type in CIRCULATION}

    def add(kind: str, wall_index: int, width: float, prefs: tuple[str, ...], serves: str) -> bool:
        wall = walls[wall_index]
        if kind == "door" and width < min_door_m:
            width = round(min_door_m, 3)
        for where in prefs:
            offset = _place(wall, width, where)
            if offset is not None and _free(openings, wall_index, offset, width):
                openings.append(PlannedOpening(kind, wall_index, offset, width, serves, tuple(sorted(wall.rooms))))
                return True
        return False

    # Entrance: the first public room on the south side, through the exterior south wall.
    if ground:
        public = [s for s in layout.spaces if s.band == "south" and s.room_type in ("livingRoom", "veranda", "diningRoom")]
        placed_entrance = False
        if layout.access == "zoned":  # through the veranda when there is one in front
            public = sorted(public, key=lambda s: (s.room_type != "veranda", s.room_type != "livingRoom"))
        for entrance_room in public if layout.access == "zoned" else public[:1]:
            if placed_entrance:
                break
            entrance_walls = [i for i, w in enumerate(walls) if w.exterior and w.rooms == {entrance_room.key}
                              and w.horizontal and abs(w.start[1] - layout.envelope.y0) < 1e-6]
            placed_entrance = bool(entrance_walls) and add(
                "door", max(entrance_walls, key=lambda i: walls[i].length), ENTRANCE_DOOR_M, ("start", "middle"), entrance_room.key)
        if not placed_entrance:  # entry hall: the exterior end wall of the corridor
            hall_ends = [i for i, w in enumerate(walls) if w.exterior and w.rooms & corridor_keys and not w.horizontal]
            placed_entrance = any(add("door", i, width, ("middle",), next(iter(walls[i].rooms)))
                                  for i in hall_ends for width in (ENTRANCE_DOOR_M, DEFAULT_DOOR_M))
        if not placed_entrance:
            problems.append("ENTRANCE_NOT_PLACEABLE")
    # Attached (en-suite) bathrooms open only from their bedroom, through the shared wall.
    ensuite_of = dict(layout.ensuites)
    for bath_key, bed_key in layout.ensuites:
        shared = [i for i, w in enumerate(walls) if w.rooms == frozenset((bath_key, bed_key))]
        if not any(add("door", i, DOOR_WIDTH_M["bathroom"], ("end", "start", "middle"), bath_key)
                   for i in sorted(shared, key=lambda i: -walls[i].length)):
            problems.append("ATTACHED_BATHROOM_NOT_ACHIEVED")
            ensuite_of.pop(bath_key, None)
    zoned = layout.access == "zoned"
    if zoned:
        for space in layout.spaces:
            if space.key in ensuite_of or (space.room_type == "hallway" and not ground):
                continue
            targets = ZONED_ACCESS.get(space.room_type, ())
            if not targets:
                continue
            width = DEFAULT_DOOR_M if space.room_type == "garage" else DOOR_WIDTH_M.get(space.room_type, DEFAULT_DOOR_M)
            if space.room_type == "hallway":
                width = 1.0
            placed = False
            for target in targets:
                shared = [i for i, w in enumerate(walls) if space.key in w.rooms and len(w.rooms) == 2
                          and any(spaces[k].room_type == target for k in w.rooms - {space.key})]
                serves = space.key
                for i in sorted(shared, key=lambda i: -walls[i].length):
                    if space.room_type == "hallway":
                        serves = swing_target(walls[i], spaces)
                    if add("door", i, width, ("end", "start", "middle"), serves):
                        placed = True
                        break
                if placed:
                    break
            if not placed:
                problems.append("ROOM_NOT_CONNECTED_TO_CIRCULATION")
    # Every other room opens onto the corridor directly (no pass-through rooms).
    for space in layout.spaces:
        if zoned or space.key in corridor_keys or space.key in ensuite_of:
            continue
        shared = [i for i, w in enumerate(walls) if space.key in w.rooms and w.rooms & corridor_keys]
        width = DOOR_WIDTH_M.get(space.room_type, DEFAULT_DOOR_M)
        if space.room_type == "garage":
            width = DEFAULT_DOOR_M
        placed = any(add("door", i, width, ("end", "start", "middle"), space.key)
                     for i in sorted(shared, key=lambda i: -walls[i].length))
        if not placed:
            problems.append("ROOM_NOT_CONNECTED_TO_CIRCULATION")
    # Open connections that support the kitchen/dining/living relationship when the rooms share a wall.
    pairs = {frozenset(("kitchen", "diningRoom")), frozenset(("livingRoom", "diningRoom"))}
    for i, wall in enumerate(walls):
        if len(wall.rooms) == 2 and frozenset(spaces[k].room_type for k in wall.rooms) in pairs \
                and not any(o.kind == "door" and o.connects == tuple(sorted(wall.rooms)) for o in openings):
            add("door", i, 1.2 if "livingRoom" in {spaces[k].room_type for k in wall.rooms} else DEFAULT_DOOR_M,
                ("middle", "start"), swing_target(wall, spaces))
    # Courtyard: one door from the circulation, glazing on circulation walls, rooms lit from the courtyard first.
    court_walls = {i for i, w in enumerate(walls) if w.exterior and any(_on_rect_edge(w, c) for c in layout.courtyards)}
    if court_walls and ground:
        circ = sorted((i for i in court_walls if walls[i].rooms & corridor_keys), key=lambda i: -walls[i].length)
        if not any(add("door", i, DEFAULT_DOOR_M, ("middle",), next(iter(walls[i].rooms))) for i in circ):
            problems.append("COURTYARD_NOT_ACCESSIBLE")
    for i in sorted(court_walls):
        if walls[i].rooms & corridor_keys:
            for width in (1.5, 1.2, 0.9):
                if add("window", i, width, ("start", "end", "middle"), next(iter(walls[i].rooms))):
                    break
    for space in layout.spaces:
        width = WINDOW_WIDTH_M.get(space.room_type, 0.0)
        mine = [i for i in court_walls if walls[i].rooms == {space.key}]
        if width > 0 and mine:
            add("window", max(mine, key=lambda i: walls[i].length), width, ("middle", "start", "end"), space.key)
    # Windows on exterior walls only.
    for space in layout.spaces:
        width = WINDOW_WIDTH_M.get(space.room_type, 0.0)
        if width <= 0:
            continue
        exterior = sorted((i for i, w in enumerate(walls) if w.exterior and w.rooms == {space.key}),
                          key=lambda i: -walls[i].length)
        done = any(o.kind == "window" and o.serves == space.key for o in openings)
        for i in exterior:
            w = width
            while w >= 0.6 - 1e-9 and not done:
                done = add("window", i, round(w, 3), ("middle", "end", "start"), space.key)
                w -= 0.3
            if done:
                break
        if not done and space.room_type in ("livingRoom", "bedroom", "kitchen", "diningRoom", "study"):
            problems.append("ROOM_WITHOUT_EXTERNAL_WINDOW")
    return openings, problems


def _on_rect_edge(wall: WallSegment, r: Rect) -> bool:
    (x0, y0), (x1, y1) = wall.start, wall.end
    if wall.horizontal:
        return (abs(y0 - r.y0) < 1e-6 or abs(y0 - r.y1) < 1e-6) and min(x0, x1) >= r.x0 - 1e-6 and max(x0, x1) <= r.x1 + 1e-6
    return (abs(x0 - r.x0) < 1e-6 or abs(x0 - r.x1) < 1e-6) and min(y0, y1) >= r.y0 - 1e-6 and max(y0, y1) <= r.y1 + 1e-6


def _touching_rect(space: PlacedSpace, wall: WallSegment) -> Rect:
    for r in space.rects:
        if _on_rect_edge(wall, r):
            return r
    return space.rect


def swing_zone(opening: PlannedOpening, wall: WallSegment, spaces: dict[str, PlacedSpace]) -> Rect | None:
    """The square swept by a door leaf inside the room it serves (used for clearance checks)."""
    if opening.kind != "door":
        return None
    room = _touching_rect(spaces[opening.serves], wall)
    (x0, y0), (x1, y1) = wall.start, wall.end
    a = opening.offset
    b = opening.offset + opening.width
    w = opening.width
    if wall.horizontal:
        lo, hi = min(x0, x1) + a, min(x0, x1) + b
        y = y0
        inside_up = room.y0 >= y - 1e-6
        return Rect(lo, y, hi, y + w) if inside_up else Rect(lo, y - w, hi, y)
    lo, hi = min(y0, y1) + a, min(y0, y1) + b
    x = x0
    inside_right = room.x0 >= x - 1e-6
    return Rect(x, lo, x + w, hi) if inside_right else Rect(x - w, lo, x, hi)
