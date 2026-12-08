"""Zoned residential floor planner: three different ways of arranging day, night and service rooms.

  compact   day rooms across the road side, sleeping rooms behind them around one short hall running away from
            the front.
  balanced  day wing on one side, sleeping wing on the other, with a short hall running across the sleeping wing
            and the largest bedroom at its end.
  spacious  living and dining form a central hub; kitchen, bedrooms and bathrooms line both sides and open from
            the hub, so there is no corridor (single storey only).

Each archetype is built with several room depths and widths. A candidate is kept only when every room meets the
customer's and the furniture minimums, no room exceeds a customer maximum, habitable rooms are not longer than
twice their width and the building is not elongated. The survivors are ordered by how well their proportions
suit the buildable region; the caller takes the first that fits inside it. All numbers are concept-design
preferences, not statutory requirements.
"""
import math
from dataclasses import dataclass, replace
from itertools import product

from app.architecture.planner import FloorLayout, PlacedSpace, PlanningError, Rect, outline
from app.architecture.program import DesignDefaults, Space

ZONED_STRATEGIES = ("compact", "balanced", "spacious")

HABITABLE_ROOMS = frozenset({"livingRoom", "diningRoom", "bedroom", "kitchen", "study"})
GROWABLE = frozenset({"livingRoom", "diningRoom", "bedroom", "kitchen", "study"})
DAY_BACK = ("diningRoom", "kitchen", "utility", "storeRoom")
NIGHT = frozenset({"bedroom", "study", "balcony", "bathroom"})
MAX_HABITABLE_RATIO = 2.0
MAX_BUILDING_RATIO = 1.7
VERANDA_DEPTH_M = 2.0
GARAGE_SIZE_M = (3.0, 5.5)


class _Infeasible(Exception):
    pass


def _r(value: float) -> float:
    return round(value, 3)


def _need(space: Space, cross: float) -> float:
    """Smallest length along a strip of width `cross` that still meets the room's two minimum sides."""
    if cross + 1e-6 >= space.min_d:
        return space.min_w
    if cross + 1e-6 >= space.min_w:
        return space.min_d
    raise _Infeasible


def _want(space: Space, cross: float) -> float:
    need = _need(space, cross)
    if space.room_type == "staircase":
        return need
    floor = {"bathroom": 1.8, "utility": 1.8, "storeRoom": 1.6}.get(space.room_type, need)
    return _r(max(need, floor, space.pref_area / cross))


def _split(total: float, spaces: list[Space], cross: float) -> list[float]:
    """Lengths for `spaces` that add up exactly to `total`: grow living/sleeping rooms, or shrink to minimums."""
    if not spaces:
        raise _Infeasible
    needs = [_need(s, cross) for s in spaces]
    wants = [_want(s, cross) for s in spaces]
    if sum(needs) > total + 1e-6:
        raise _Infeasible
    surplus = total - sum(wants)
    if surplus >= 0:
        grow = [i for i, s in enumerate(spaces) if s.room_type in GROWABLE] or [
            i for i, s in enumerate(spaces) if s.room_type != "staircase"] or list(range(len(spaces)))
        base = sum(wants[i] for i in grow)
        for i in grow:
            wants[i] += surplus * wants[i] / base
    else:
        slack = sum(w - n for w, n in zip(wants, needs))
        wants = [w + surplus * (w - n) / slack for w, n in zip(wants, needs)]
    out, at = [], 0.0
    for i, w in enumerate(wants):
        end = total if i == len(wants) - 1 else _r(at + w)
        out.append(_r(end - at))
        at = end
    return out


@dataclass
class _Rooms:
    living: Space
    day: list[Space]  # dining, kitchen, utility, store of this floor
    units: list[list[Space]]  # sleeping units: a bedroom with its attached bathroom, or one room
    stair: Space | None


def _units(spaces: list[Space], ensuites: dict[str, str]) -> list[list[Space]]:
    """Bedrooms first, shared bathrooms spread between them so they sit together in the middle of the zone."""
    night = [s for s in spaces if s.room_type in NIGHT]
    attached = {str(s.slot_id): s for s in night if ensuites.get(str(s.slot_id)) in {str(b.slot_id) for b in night}}
    beds, baths = [], []
    for s in sorted(night, key=lambda s: (s.room_type != "bedroom", not s.master, s.room_type, str(s.slot_id))):
        key = str(s.slot_id)
        if key in attached:
            continue
        unit = [s] + [b for bath, b in sorted(attached.items()) if ensuites[bath] == key]
        (baths if s.room_type == "bathroom" else beds).append(unit)
    ordered: list[list[Space]] = []
    for i in range(max(len(beds), len(baths))):
        ordered += beds[i:i + 1] + baths[i:i + 1]
    return ordered


def _unit_want(unit: list[Space], cross: float) -> float:
    return sum(_want(s, cross) for s in unit)


def _balance(units: list[list[Space]], cross_a: float, cross_b: float, used_a: float = 0.0, used_b: float = 0.0):
    """Largest units first, each to the shorter side; keeps the two strips close in length."""
    a, b = [], []
    for unit in sorted(units, key=lambda u: -_unit_want(u, cross_a)):
        if used_a <= used_b:
            a.append(unit)
            used_a += _unit_want(unit, cross_a)
        else:
            b.append(unit)
            used_b += _unit_want(unit, cross_b)
    return a, b


def _flat(units: list[list[Space]]) -> list[Space]:
    return [s for u in units for s in u]


class _Floor:
    def __init__(self, level: int):
        self.level = level
        self.placed: list[PlacedSpace] = []
        self.source: dict[str, Space] = {}

    def room(self, space: Space, x0: float, y0: float, x1: float, y1: float, band: str) -> None:
        key = str(space.slot_id)
        self.placed.append(PlacedSpace(key, space.room_type, Rect(_r(x0), _r(y0), _r(x1), _r(y1)), band, space.master))
        self.source[key] = space

    def hall(self, x0: float, y0: float, x1: float, y1: float) -> None:
        self.placed.append(PlacedSpace(f"corridor-{self.level}", "hallway", Rect(_r(x0), _r(y0), _r(x1), _r(y1)), "corridor"))

    def row(self, spaces: list[Space], x0: float, y0: float, total: float, depth: float, band: str) -> None:
        x = x0
        for space, w in zip(spaces, _split(_r(total), spaces, depth)):
            self.room(space, x, y0, _r(x + w), _r(y0 + depth), band)
            x = _r(x + w)

    def column(self, spaces: list[Space], x0: float, y0: float, width: float, total: float, band: str) -> None:
        y = y0
        for space, d in zip(spaces, _split(_r(total), spaces, width)):
            self.room(space, x0, y, _r(x0 + width), _r(y + d), band)
            y = _r(y + d)


# ------------------------------------------------------------------ compact
def _compact(rooms: dict[int, _Rooms], c: float, day_depth: float, column: float) -> list[_Floor]:
    ground = rooms[0]
    two = len(rooms) > 1
    front = [ground.living] + ground.day
    day_w = _r(sum(_want(s, day_depth) for s in front))
    night_w = _r(2 * column + c)
    width = max(day_w, night_w)
    if two or width - night_w < 1.5:
        night_w = width
    # The hall starts against the dining room (or the living room) so it opens from the day zone.
    widths = _split(width, front, day_depth)
    dining_at = widths[0] if any(s.room_type == "diningRoom" for s in front) else widths[0] - c - 0.2
    least = 2.4
    left = _r(min(max(dining_at + 0.1, least), night_w - c - least))
    right = _r(night_w - left - c)

    floors = [_Floor(level) for level in sorted(rooms)]
    stair_d = _need(ground.stair, left) if two and ground.stair else 0.0
    if two:
        upper = rooms[1]
        if not ground.stair or not upper.stair:
            raise _Infeasible
        ordered = upper.units
        front_left = ordered[:1]
        back_left = [u for u in ordered[1:] if u[0].room_type == "bathroom"][:1]
        upper_right = [u for u in ordered[1:] if u not in back_left]
        if not front_left or not upper_right:
            raise _Infeasible
        ground_units = ground.units
        g_left = [u for u in ground_units if u[0].room_type == "bathroom"][:1]
        g_right = [u for u in ground_units if u not in g_left]
        if not g_right:
            g_left, g_right = [], g_left
        night_d = max(
            stair_d + sum(_unit_want(u, left) for u in g_left),
            sum(_unit_want(u, right) for u in g_right),
            stair_d + sum(_unit_want(u, left) for u in back_left),
            sum(_unit_want(u, right) for u in upper_right) - day_depth)
        if not g_left and night_d > stair_d:
            night_d = max(night_d, stair_d + 2.1)
    else:
        if ground.stair:
            raise _Infeasible
        used = (0.0, 0.0)
        g_left, g_right = _balance(ground.units, left, right, *used)
        if not g_left or not g_right:
            raise _Infeasible
        night_d = max(sum(_unit_want(u, left) for u in g_left), sum(_unit_want(u, right) for u in g_right))
    night_d = _r(night_d)

    g = floors[0]
    g.row(front, 0.0, 0.0, width, day_depth, "south")
    top = _r(day_depth + night_d)
    g.hall(left, day_depth, left + c, top)
    if two:
        g.room(ground.stair, 0.0, day_depth, left, day_depth + stair_d, "west")
        rest = _flat(g_left)
        if rest:
            g.column(rest, 0.0, _r(day_depth + stair_d), left, _r(night_d - stair_d), "west")
        elif night_d - stair_d > 1e-6:
            raise _Infeasible
    else:
        g.column(_flat(g_left), 0.0, day_depth, left, night_d, "west")
    g.column(_flat(g_right), _r(left + c), day_depth, right, night_d, "east")

    if two:
        u = floors[1]
        u.hall(left, 0.0, left + c, top)
        u.column(_flat(front_left), 0.0, 0.0, left, day_depth, "west")
        u.room(rooms[1].stair, 0.0, day_depth, left, day_depth + stair_d, "west")
        rest = _flat(back_left)
        if rest:
            u.column(rest, 0.0, _r(day_depth + stair_d), left, _r(night_d - stair_d), "west")
        elif night_d - stair_d > 1e-6:
            raise _Infeasible
        u.column(_flat(upper_right), _r(left + c), 0.0, right, top, "east")
    return floors


# ------------------------------------------------------------------ balanced
def _balanced(rooms: dict[int, _Rooms], c: float, row: float, wing: float) -> list[_Floor]:
    ground = rooms[0]
    two = len(rooms) > 1
    day = [s for s in ground.day if s.room_type in ("diningRoom", "kitchen")]
    service = [s for s in ground.day if s not in day]  # beside the kitchen, at the start of the sleeping wing
    if not day:
        raise _Infeasible
    living_d = _r(row + c)
    day_w = _r(max(wing, _need(ground.living, living_d), sum(_want(s, row) for s in day)))
    service_w = sum(_want(s, row) for s in service)
    depth = _r(2 * row + c)
    stair_w = 0.0
    end: list[Space] = []
    end_w = 0.0
    units = list(ground.units)
    if two:
        upper = rooms[1]
        if not ground.stair or not upper.stair:
            raise _Infeasible
        stair_w = _need(ground.stair, row)
        g_front, g_back = _balance(units, row, row, stair_w, service_w)
        g_back = [[s] for s in service] + g_back
        over_day = upper.units[:1]
        u_front, u_back = _balance(upper.units[1:], row, row, day_w + stair_w, 0.0)
        if not over_day or not u_back:
            raise _Infeasible
        _need(_flat(over_day)[0], row)
        wing_w = max(stair_w + sum(_unit_want(u, row) for u in g_front), sum(_unit_want(u, row) for u in g_back),
                     stair_w + sum(_unit_want(u, row) for u in u_front), sum(_unit_want(u, row) for u in u_back) - day_w)
    else:
        if ground.stair:
            raise _Infeasible
        if len(units) >= 4 and len(units[0]) > 1:  # a bedroom suite closes the end of the hall
            end = units.pop(0)
            end_w = _r(max(3.3, _need(end[0], depth), sum(s.pref_area for s in end) / depth))
        g_front, g_back = _balance(units, row, row, 0.0, service_w)
        g_back = [[s] for s in service] + g_back
        if not g_back:
            raise _Infeasible
        wing_w = max(sum(_unit_want(u, row) for u in g_front), sum(_unit_want(u, row) for u in g_back))
    wing_w = _r(wing_w)
    total_w = _r(day_w + wing_w + end_w)
    back_y = _r(row + c)

    floors = [_Floor(level) for level in sorted(rooms)]
    g = floors[0]
    g.room(ground.living, 0.0, 0.0, day_w, living_d, "south")
    g.row(day, 0.0, living_d, day_w, row, "north")
    g.hall(day_w, row, day_w + wing_w, back_y)
    if two:
        g.room(ground.stair, day_w, 0.0, day_w + stair_w, row, "south")
        rest = _flat(g_front)
        if rest:
            g.row(rest, _r(day_w + stair_w), 0.0, _r(wing_w - stair_w), row, "east")
        elif wing_w - stair_w > 1e-6:
            raise _Infeasible
    else:
        g.row(_flat(g_front), day_w, 0.0, wing_w, row, "east")
    g.row(_flat(g_back), day_w, back_y, wing_w, row, "east")
    if end:
        x0 = _r(day_w + wing_w)
        if len(end) == 1:
            g.room(end[0], x0, 0.0, total_w, depth, "east")
        else:  # bedroom against the hall end, its attached bathroom behind it
            g.column(end, x0, 0.0, end_w, depth, "east")

    if two:
        u = floors[1]
        u.hall(0.0, row, total_w, back_y)
        u.row(_flat(over_day), 0.0, 0.0, day_w, row, "west")
        u.room(rooms[1].stair, day_w, 0.0, day_w + stair_w, row, "south")
        rest = _flat(u_front)
        if rest:
            u.row(rest, _r(day_w + stair_w), 0.0, _r(wing_w - stair_w), row, "east")
        elif wing_w - stair_w > 1e-6:
            raise _Infeasible
        u.row(_flat(u_back), 0.0, back_y, total_w, row, "north")
    return floors


# ------------------------------------------------------------------ spacious
def _spacious(rooms: dict[int, _Rooms], c: float, hub: float, side: float) -> list[_Floor]:
    ground = rooms[0]
    kitchen = [s for s in ground.day if s.room_type == "kitchen"]
    dining = next((s for s in ground.day if s.room_type == "diningRoom"), None)
    service = [s for s in ground.day if s.room_type in ("utility", "storeRoom")]
    if len(rooms) > 1 or ground.stair or not kitchen:
        raise _Infeasible
    seed = sum(_want(s, side) for s in kitchen + service)
    right_units, left_units = _balance(ground.units, side, side, seed, 0.0)
    if not left_units:
        raise _Infeasible
    right = _flat(right_units) + service + kitchen  # kitchen at the back, beside the dining room
    left = _flat(left_units)
    depth = _r(max(sum(_want(s, side) for s in left), sum(_want(s, side) for s in right),
                   _need(ground.living, hub) + (_need(dining, hub) if dining else 0.0), 7.6 if dining else 6.8))
    g = _Floor(0)
    g.column(left, 0.0, 0.0, side, depth, "west")
    g.column(right, _r(side + hub), 0.0, side, depth, "east")
    # Divide the hub where every side room still has a door's width of wall against living or dining.
    if dining:
        preferred = max(_need(dining, hub), min(5.4, depth * 0.4))
        options = sorted((_r(_need(dining, hub) + i * 0.1) for i in range(40)), key=lambda d: abs(d - preferred))
    else:  # the living room is the whole hub
        options = [0.0]
    sides = [p.rect for p in g.placed]
    kitchen_rect = next(p.rect for p in g.placed if p.room_type == "kitchen")
    dining_d = next((d for d in options if depth - d + 1e-6 >= _need(ground.living, hub)
                     and (not dining or kitchen_rect.y1 - max(kitchen_rect.y0, depth - d) >= 1.1)
                     and all(max(min(q.y1, depth - d) - q.y0, q.y1 - max(q.y0, depth - d)) >= 1.1 for q in sides)), None)
    if dining_d is None:
        raise _Infeasible
    living_d = _r(depth - dining_d)
    g.room(ground.living, side, 0.0, side + hub, living_d, "south")
    if dining:
        g.room(dining, side, living_d, side + hub, depth, "north")
    return [g]


_ARCHETYPES = {
    "compact": (_compact, (3.6, 3.9, 4.2, 4.5, 4.8), (3.0, 3.3, 3.6, 4.0, 4.5, 5.0), 0.014),
    "balanced": (_balanced, (3.3, 3.6, 3.9, 4.2), (4.2, 4.8, 5.4, 6.0, 6.6), 0.005),
    "spacious": (_spacious, (4.5, 5.0, 5.5, 6.0, 6.4), (3.3, 3.6, 4.0, 4.4), 0.001),
}


def _attach(floor: _Floor, verandas: list[Space], garages: list[Space]) -> None:
    """Veranda in front of the living room, garage beside the building: both outside the main rectangle."""
    if verandas:
        living = next(p for p in floor.placed if p.room_type == "livingRoom").rect
        x = living.x0
        # leave part of the living room's front wall open for its window
        span = max(max(v.min_d for v in verandas), living.w - 2.1)
        if living.w - span < 0.3:
            span = living.w
        width = _r(span / len(verandas))
        for i, v in enumerate(verandas):
            x1 = _r(living.x0 + span) if i == len(verandas) - 1 else _r(x + width)
            floor.room(v, x, _r(living.y0 - max(VERANDA_DEPTH_M, v.min_w)), x1, living.y0, "south")
            x = x1
    for i, garage in enumerate(garages):
        left = min(p.rect.x0 for p in floor.placed)
        base = min(p.rect.y0 for p in floor.placed if p.room_type == "livingRoom")
        floor.room(garage, _r(left - max(GARAGE_SIZE_M[0], garage.min_w)), base, left,
                   _r(base + max(GARAGE_SIZE_M[1], garage.min_d)), "west")


def _check(floor: _Floor) -> None:
    for placed in floor.placed:
        space = floor.source.get(placed.key)
        if space is None:
            continue
        short, long_ = sorted((placed.rect.w, placed.rect.d))
        if short + 1e-3 < space.min_w or long_ + 1e-3 < space.min_d:
            raise _Infeasible
        limits = [v for v in (space.max_w, space.max_d) if v is not None]
        if limits and (long_ > max(limits) + 1e-3 or (len(limits) == 2 and short > min(limits) + 1e-3)):
            raise _Infeasible
        if space.room_type in HABITABLE_ROOMS and long_ / short > MAX_HABITABLE_RATIO:
            raise _Infeasible


def _layouts(floors: list[_Floor], ensuites: dict[str, str]) -> list[FloorLayout]:
    dx = min(p.rect.x0 for p in floors[0].placed)
    dy = min(p.rect.y0 for p in floors[0].placed)
    out = []
    for floor in floors:
        placed = tuple(replace(p, rect=Rect(_r(p.rect.x0 - dx), _r(p.rect.y0 - dy), _r(p.rect.x1 - dx), _r(p.rect.y1 - dy)))
                       for p in floor.placed)
        keys = {p.key for p in placed}
        envelope = Rect(min(p.rect.x0 for p in placed), min(p.rect.y0 for p in placed),
                        max(p.rect.x1 for p in placed), max(p.rect.y1 for p in placed))
        out.append(FloorLayout(floor.level, placed, envelope,
                               ensuites=tuple(sorted((b, d) for b, d in ensuites.items() if b in keys and d in keys)),
                               access="zoned"))
    return out


def plan_zoned(strategy: str, floors: dict[int, list[Space]], defaults: DesignDefaults,
               ensuites: dict[str, str] | None = None, region: tuple[float, float] | None = None) -> list[list[FloorLayout]]:
    """Every acceptable candidate for one archetype, best suited to the buildable region first."""
    ensuites = ensuites or {}
    if sorted(floors) not in ([0], [0, 1]):
        raise PlanningError("ZONED_LAYOUT_UNSUPPORTED")
    if strategy == "compact":  # efficient footprint: sizes half way between preferred and minimum
        floors = {level: [replace(s, pref_w=(s.pref_w + s.min_w) / 2, pref_d=(s.pref_d + s.min_d) / 2) for s in spaces]
                  for level, spaces in floors.items()}
    verandas = [s for s in floors[0] if s.room_type == "veranda"]
    garages = [s for s in floors[0] if s.room_type == "garage"]
    rooms: dict[int, _Rooms] = {}
    for level, spaces in floors.items():
        living = next((s for s in spaces if s.room_type == "livingRoom"), None)
        if level == 0 and living is None:
            raise PlanningError("ZONED_LAYOUT_UNSUPPORTED")
        day = sorted((s for s in spaces if s.room_type in DAY_BACK), key=lambda s: (DAY_BACK.index(s.room_type), str(s.slot_id)))
        stairs = [s for s in spaces if s.room_type == "staircase"]
        placed_here = 1 if level == 0 else 0
        known = placed_here + len(day) + len([s for s in spaces if s.room_type in NIGHT]) + len(stairs[:1])
        if level == 0:
            known += len(verandas) + len(garages)
        if known != len(spaces) or (level > 0 and day):
            raise PlanningError("ZONED_LAYOUT_UNSUPPORTED")
        rooms[level] = _Rooms(living, day, _units(spaces, ensuites), stairs[0] if stairs else None)

    build, first, second, area_weight = _ARCHETYPES[strategy]
    target = min(1.35, max(0.85, region[0] / region[1])) if region else 1.2
    found = []
    for index, (a, b) in enumerate(product(first, second)):
        try:
            built = build(rooms, defaults.corridorWidthM, a, b)
            _attach(built[0], verandas, garages)
            for floor in built:
                _check(floor)
        except _Infeasible:
            continue
        layouts = _layouts(built, ensuites)
        envelope = layouts[0].envelope
        ratio = envelope.w / envelope.d
        if max(ratio, 1 / ratio) > MAX_BUILDING_RATIO:
            continue
        stretch = sum(max(0.0, max(p.rect.w, p.rect.d) / min(p.rect.w, p.rect.d) - 1.5)
                      for l in layouts for p in l.spaces if p.room_type in HABITABLE_ROOMS)
        elongated = max(0.0, max(ratio, 1 / ratio) - 1.6)
        stretch += 4 * sum(max(0.0, max(p.rect.w, p.rect.d) / min(p.rect.w, p.rect.d) - 2.2)
                       for l in layouts for p in l.spaces if p.room_type in ("bathroom", "utility", "storeRoom"))
        cost = (abs(math.log(ratio / target)) * 0.5 + elongated * 3.0 + stretch * 0.25
                + sum(outline(l).area for l in layouts) * area_weight)
        found.append((round(cost, 6), index, layouts))
    if not found:
        raise PlanningError("ZONED_LAYOUT_UNSATISFIABLE")
    return [layouts for _, _, layouts in sorted(found, key=lambda f: f[:2])]
