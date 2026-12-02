"""Wing-based footprint strategies: linear, L-shaped, courtyard and U-shaped houses (architectural engine 3).

Each strategy builds a genuine orthogonal tiling of room rectangles plus one compound circulation space, so the
canonical wall network (app.architecture.walls), openings, furniture and the independent quality gate apply
unchanged. The footprints are real building shapes, not outlines drawn around a rectangular plan:

* ``linear-gallery``  one row of rooms with a gallery corridor behind it (narrow sites; multi-storey capable).
* ``l-shaped-wings``  a day wing (public + service) along the entrance side and a night wing (bedrooms) at
                      right angles, joined by one L-shaped corridor; the inner angle is a private garden.
* ``courtyard-house`` rooms on four sides of an open courtyard; a U-shaped gallery rings three sides of the
                      courtyard and the fourth side is closed by the living/dining rooms that face into it.
* ``u-shaped-court``  as the courtyard house, but the court stays open on the far side (U footprint).

The courtyard is never floor area: it is declared on the layout, bounded by exterior walls and excluded from gross
and net areas. Its minimum size (``COURTYARD_MIN_M``) and the minimum projection of an L arm are concept-design
defaults, not regulations. A strategy that does not suit the programme raises PlanningError with a specific
code; nothing is forced onto a site that cannot take it (the envelope fit is checked by the engine).
"""
from __future__ import annotations

from app.architecture.planner import (
    FloorLayout, PlacedSpace, PlanningError, Rect, _r, _stretch, _width_for, band_depth, group_ensuites,
)
from app.architecture.program import PRIVATE, PUBLIC, DesignDefaults, Space

WING_STRATEGIES = ("linear-gallery", "l-shaped-wings", "courtyard-house", "u-shaped-court")
COURTYARD_MIN_M = 3.0      # concept-design default: smallest usable open court side
L_ARM_MIN_M = 2.4          # concept-design default: an L arm must project at least this far
SINGLE_STOREY_ONLY = frozenset({"courtyard-house", "u-shaped-court"})
FOOTPRINT_OF = {"linear-gallery": "LINEAR", "l-shaped-wings": "L_SHAPED", "courtyard-house": "COURTYARD",
                "u-shaped-court": "U_SHAPED"}

DAY_ORDER = ("veranda", "livingRoom", "diningRoom", "kitchen", "utility", "storeRoom", "garage")
NIGHT_ORDER = ("study", "bedroom", "balcony")


def _key(s: Space) -> str:
    return str(s.slot_id)


def _ordered(spaces: list[Space], order: tuple[str, ...]) -> list[Space]:
    rank = {t: i for i, t in enumerate(order)}
    return sorted(spaces, key=lambda s: (rank.get(s.room_type, len(rank)), not s.master, _key(s)))


def _units(night: list[Space], baths: list[Space], ensuites: dict[str, str]) -> list[list[Space]]:
    """Bedroom + its attached bathroom(s) stay together; other bathrooms follow as their own units."""
    attached = {b: d for b, d in ensuites.items()}
    by_bed: dict[str, list[Space]] = {}
    loose: list[Space] = []
    for b in baths:
        (by_bed.setdefault(attached[_key(b)], []) if _key(b) in attached else loose).append(b)
    units = [[s, *by_bed.pop(_key(s), [])] for s in _ordered(night, NIGHT_ORDER)]
    units += [[b] for bs in by_bed.values() for b in bs]  # bedroom on another floor (should not happen here)
    units += [[b] for b in loose]
    return units


def _zones(spaces: list[Space], ensuites: dict[str, str]):
    stair = [s for s in spaces if s.room_type == "staircase"]
    rest = [s for s in spaces if s.room_type != "staircase"]
    baths = [s for s in rest if s.room_type == "bathroom"]
    night = [s for s in rest if s.zone == PRIVATE]
    day = [s for s in rest if s not in night and s not in baths]
    units = _units(night, baths, ensuites)
    # With two or more unattached bathrooms, one serves the day wing as a guest bathroom.
    loose = [u for u in units if len(u) == 1 and u[0].room_type == "bathroom"]
    guest: list[Space] = []
    if len(loose) >= 2:
        guest = loose[-1]
        units.remove(loose[-1])
    return stair, _ordered(day, DAY_ORDER) + guest, units


def _row(spaces: list[Space], widths: list[float], depth: float, origin: float, at: float, *, axis: str,
         band: str, after: float | None = None) -> list[PlacedSpace]:
    """Place rooms consecutively along `axis` from `origin`; `at` is the fixed coordinate of their near face.

    axis "x": rooms span y in [at, at + depth]; axis "y": rooms span x in [at, at + depth].
    """
    out: list[PlacedSpace] = []
    pos = origin
    for space, w in zip(spaces, widths):
        if axis == "x":
            rect = Rect(_r(pos), _r(at), _r(pos + w), _r(at + depth))
        else:
            rect = Rect(_r(at), _r(pos), _r(at + depth), _r(pos + w))
        out.append(PlacedSpace(_key(space), space.room_type, rect, band, space.master))
        pos += w
    return out


def _widths(spaces: list[Space], depth: float) -> list[float]:
    return [_width_for(s, depth) for s in spaces]


def _fit(spaces: list[Space], depth: float, target: float, defaults: DesignDefaults, must: bool) -> list[float]:
    widths = _stretch(spaces, _widths(spaces, depth), target, defaults)
    if must and sum(widths) < target - 1e-6:
        widths = _stretch(spaces, widths, target, defaults, must_reach=True)
    return widths


def _pairs(placed: list[PlacedSpace], ensuites: dict[str, str]) -> tuple[tuple[str, str], ...]:
    keys = {p.key for p in placed}
    return tuple(sorted((b, d) for b, d in ensuites.items() if b in keys and d in keys))


def plan_wings(strategy: str, floors: dict[int, list[Space]], defaults: DesignDefaults,
               ensuites: dict[str, str] | None = None) -> list[FloorLayout]:
    ensuites = ensuites or {}
    if strategy in SINGLE_STOREY_ONLY and set(floors) != {0}:
        raise PlanningError("STRATEGY_SINGLE_STOREY_ONLY")
    if strategy == "linear-gallery":
        return _linear(floors, defaults, ensuites)
    stair, day, units = _zones(floors[0], ensuites)
    if strategy == "l-shaped-wings":
        if set(floors) != {0}:
            return _l_multi(floors, defaults, ensuites)
        if stair:
            raise PlanningError("STAIR_WITHOUT_UPPER_FLOOR")
        return [_l_shape(day, units, defaults, ensuites)]
    if stair:
        raise PlanningError("STRATEGY_SINGLE_STOREY_ONLY")
    if strategy in ("courtyard-house", "u-shaped-court"):
        return [_court(day, units, defaults, ensuites, closed=strategy == "courtyard-house")]
    raise PlanningError("UNKNOWN_STRATEGY")


# ------------------------------------------------------------------------------------------------ linear
def _linear(floors: dict[int, list[Space]], defaults: DesignDefaults, ensuites: dict[str, str]) -> list[FloorLayout]:
    """Single-loaded bar: rooms in one row (public -> service -> private), gallery corridor behind them."""
    rows: dict[int, list[Space]] = {}
    for level, spaces in floors.items():
        stair, day, units = _zones(spaces, ensuites)
        rows[level] = stair + day + [s for u in units for s in u]
    depth = max(band_depth(r, defaults) for r in rows.values() if r)
    if depth <= 0:
        raise PlanningError("ROOM_PROGRAM_SIZE_UNSUPPORTED")
    c = defaults.corridorWidthM
    natural = {lvl: sum(_widths(r, depth)) for lvl, r in rows.items()}
    ground_len = max(natural.values())
    layouts = []
    for level in sorted(rows):
        row = rows[level]
        target = ground_len if level == 0 else natural[level]
        widths = _fit(row, depth, target, defaults, must=level == 0)
        if level == 0 and sum(widths) < ground_len - 1e-6:
            raise PlanningError("UPPER_FLOOR_LAYOUT_UNSATISFIABLE")
        placed = _row(row, widths, depth, 0.0, 0.0, axis="x", band="south")
        length = _r(sum(widths))
        placed.append(PlacedSpace(f"corridor-{level}", "hallway", Rect(0.0, depth, length, _r(depth + c)), "corridor"))
        layouts.append(FloorLayout(level, tuple(placed), Rect(0.0, 0.0, length, _r(depth + c)),
                                   ensuites=_pairs(placed, ensuites), footprint="LINEAR"))
    return layouts


# ------------------------------------------------------------------------------------------------ L shape
def _l_shape(day: list[Space], units: list[list[Space]], defaults: DesignDefaults,
             ensuites: dict[str, str]) -> FloorLayout:
    night = [s for u in units for s in u]
    if not day or not night:
        raise PlanningError("L_SHAPE_NEEDS_DAY_AND_NIGHT_ZONES")
    c = defaults.corridorWidthM
    ds, dn = band_depth(day, defaults), band_depth(night, defaults)
    arm = dn + c  # thickness of the night wing (rooms + corridor), measured along x
    target = max(sum(_widths(day, ds)), arm + L_ARM_MIN_M)
    day_w = _fit(day, ds, target, defaults, must=False)
    length = _r(sum(day_w))
    if length - arm < L_ARM_MIN_M - 1e-6:
        raise PlanningError("L_SHAPE_ARM_TOO_SHORT")
    night_w = _widths(night, dn)
    reach = _r(sum(night_w))
    if reach < L_ARM_MIN_M - 1e-6:
        raise PlanningError("L_SHAPE_ARM_TOO_SHORT")
    y_wing = _r(ds + c)
    placed = _row(day, day_w, ds, 0.0, 0.0, axis="x", band="south")
    placed += _row(night, night_w, dn, y_wing, _r(length - c - dn), axis="y", band="west")
    corridor = PlacedSpace("corridor-0", "hallway", Rect(0.0, ds, length, y_wing), "corridor",
                           extra=(Rect(_r(length - c), y_wing, length, _r(y_wing + reach)),))
    placed.append(corridor)
    return FloorLayout(0, tuple(placed), Rect(0.0, 0.0, length, _r(y_wing + reach)),
                       ensuites=_pairs(placed, ensuites), footprint="L_SHAPED")


def _l_multi(floors: dict[int, list[Space]], defaults: DesignDefaults, ensuites: dict[str, str]) -> list[FloorLayout]:
    """Multi-storey L: the day wing stays single-storey (its roof can serve as a terrace); upper floors stand on the
    night wing. The staircase is the first room of the night wing on every level, so it stacks exactly; the ground
    night wing is lengthened (living/sleeping rooms stretch) only as far as needed to carry the floors above."""
    stair, day, units = _zones(floors[0], ensuites)
    if not stair:
        raise PlanningError("STAIR_REQUIRED_FOR_UPPER_FLOORS")
    night = stair[:1] + [s for u in units for s in u]
    uppers: dict[int, list[Space]] = {}
    for level in sorted(l for l in floors if l > 0):
        ustair, uday, uunits = _zones(floors[level], ensuites)
        if not ustair:
            raise PlanningError("STAIR_NOT_CONTINUOUS")
        uppers[level] = ustair[:1] + uday + [s for u in uunits for s in u]
    if not day:
        raise PlanningError("L_SHAPE_NEEDS_DAY_AND_NIGHT_ZONES")
    c = defaults.corridorWidthM
    ds = band_depth(day, defaults)
    dn = max(band_depth(night, defaults), *(band_depth(u, defaults) for u in uppers.values()))
    arm = dn + c
    stair_w = _width_for(stair[0], dn)
    for spaces in uppers.values():
        if abs(_width_for(spaces[0], dn) - stair_w) > 1e-6:
            raise PlanningError("STAIR_NOT_CONTINUOUS")
    upper_len = {lvl: _r(sum(_widths(u, dn))) for lvl, u in uppers.items()}
    # The ground arm must carry the floors above. If its own rooms are too short, day rooms (service first, then
    # dining) move under the bedrooms rather than inflating a bathroom or the stair.
    movable = [s for s in reversed(day) if s.room_type in ("storeRoom", "utility", "kitchen", "diningRoom")]
    while sum(_widths(night, dn)) < max(upper_len.values()) - 1e-6 and movable and len(day) > 1:
        room = movable.pop(0)
        day.remove(room)
        night.insert(1, room)
    day_w = _fit(day, ds, max(sum(_widths(day, ds)), arm + L_ARM_MIN_M), defaults, must=False)
    length = _r(sum(day_w))
    if length - arm < L_ARM_MIN_M - 1e-6:
        raise PlanningError("L_SHAPE_ARM_TOO_SHORT")
    reach = _r(max(sum(_widths(night, dn)), *upper_len.values()))
    night_w = _fit(night, dn, reach, defaults, must=True)
    if sum(night_w) < max(upper_len.values()) - 1e-6:
        raise PlanningError("UPPER_FLOOR_LAYOUT_UNSATISFIABLE")
    y_wing = _r(ds + c)
    x_col = _r(length - c - dn)
    ground = _row(day, day_w, ds, 0.0, 0.0, axis="x", band="south")
    ground += _row(night, night_w, dn, y_wing, x_col, axis="y", band="west")
    ground.append(PlacedSpace("corridor-0", "hallway", Rect(0.0, ds, length, y_wing), "corridor",
                              extra=(Rect(_r(length - c), y_wing, length, _r(y_wing + sum(night_w))),)))
    envelope = Rect(0.0, 0.0, length, _r(y_wing + sum(night_w)))
    layouts = [FloorLayout(0, tuple(ground), envelope, ensuites=_pairs(ground, ensuites), footprint="L_SHAPED")]
    for level, spaces in uppers.items():
        widths = _widths(spaces, dn)
        placed = _row(spaces, widths, dn, y_wing, x_col, axis="y", band="west")
        placed.append(PlacedSpace(f"corridor-{level}", "hallway", Rect(_r(length - c), y_wing, length, _r(y_wing + sum(widths))), "corridor"))
        layouts.append(FloorLayout(level, tuple(placed), envelope, ensuites=_pairs(placed, ensuites), footprint="L_SHAPED"))
    return layouts


# ------------------------------------------------------------------------------------------------ courtyard / U
COURT_FACING = ("diningRoom", "livingRoom", "study")


def _court(day: list[Space], units: list[list[Space]], defaults: DesignDefaults, ensuites: dict[str, str],
           *, closed: bool) -> FloorLayout:
    if not units:
        raise PlanningError("COURTYARD_NEEDS_PRIVATE_WING")
    c = defaults.corridorWidthM
    north: list[Space] = []
    if closed:
        # The far side of the courtyard is closed by up to two day rooms that look into it. The entrance room
        # (living, or veranda) stays on the entrance side.
        # Kitchen and dining together (functional pair, both lit from the court); otherwise dining or study, or
        # the living room when a veranda can take the entrance.
        entrance_ok = any(s.room_type == "veranda" for s in day)
        kinds = {s.room_type for s in day}
        wanted = ("diningRoom", "kitchen") if {"diningRoom", "kitchen"} <= kinds else COURT_FACING
        for kind in wanted:
            for s in day:
                if s.room_type == kind and len(north) < 2 and s not in north and (kind != "livingRoom" or entrance_ok):
                    north.append(s)
        if not north:
            raise PlanningError("COURTYARD_NOT_CLOSABLE")
    south = [s for s in day if s not in north]
    if not south:
        raise PlanningError("COURTYARD_NEEDS_ENTRANCE_ZONE")
    if len(units) < 2:
        raise PlanningError("COURTYARD_NEEDS_TWO_WINGS")
    half = (len(units) + 1) // 2
    west = [s for u in units[:half] for s in u]
    east = [s for u in units[half:] for s in u]
    ds = band_depth(south, defaults)
    dw = band_depth(west, defaults)
    de = band_depth(east, defaults)
    dn = band_depth(north, defaults) if north else 0.0
    court_w = max(COURTYARD_MIN_M, sum(_widths(north, dn)) if north else 0.0,
                  sum(_widths(south, ds)) - dw - de - 2 * c)
    width = _r(dw + c + court_w + c + de)
    west_w, east_w = _widths(west, dw), _widths(east, de)
    arm_len = max(sum(west_w), sum(east_w))
    court_d = max(COURTYARD_MIN_M, arm_len - dn)
    top_arm = _r(court_d + dn)  # length of the side arms from the south gallery to the far face
    south_w = _fit(south, ds, width, defaults, must=False)
    west_w = _fit(west, dw, top_arm, defaults, must=False)
    east_w = _fit(east, de, top_arm, defaults, must=False)
    y0 = _r(ds + c)
    x_court = _r(dw + c)
    placed = _row(south, south_w, ds, 0.0, 0.0, axis="x", band="south")
    placed += _row(west, west_w, dw, y0, 0.0, axis="y", band="west")
    placed += _row(east, east_w, de, y0, _r(width - de), axis="y", band="east")
    extra = [Rect(dw, y0, x_court, _r(y0 + top_arm)), Rect(_r(width - de - c), y0, _r(width - de), _r(y0 + top_arm))]
    court_x1 = _r(width - de - c)
    if north:
        north_w = _fit(north, dn, _r(court_x1 - x_court), defaults, must=True)
        placed += _row(north, north_w, dn, x_court, _r(y0 + court_d), axis="x", band="north")
    placed.append(PlacedSpace("corridor-0", "hallway", Rect(0.0, ds, width, y0), "corridor", extra=tuple(extra)))
    court = Rect(x_court, y0, court_x1, _r(y0 + court_d))
    if court.w < COURTYARD_MIN_M - 1e-6 or court.d < COURTYARD_MIN_M - 1e-6:
        raise PlanningError("COURTYARD_TOO_SMALL")
    return FloorLayout(0, tuple(placed), Rect(0.0, 0.0, width, _r(y0 + top_arm)), courtyards=(court,),
                       ensuites=_pairs(placed, ensuites), footprint="COURTYARD" if closed else "U_SHAPED")
