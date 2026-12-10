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

The courtyard and U houses also build upper floors (WP04/WP05). Every level repeats the same ring of bands
around the same court, so the court is one continuous void open to the sky on every level, upper rooms stand on
ground rooms (checked, never assumed) and the staircase is the first room of the west arm on every level, which
stacks it exactly. Unsupported upper geometry is refused with UPPER_FLOOR_NOT_SUPPORTED rather than invented
structure; nothing cantilevers over the court.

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
MIN_WALL_M = 0.3           # shortest exterior wall segment the wall network accepts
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
    if strategy == "linear-gallery":
        return _linear(floors, defaults, ensuites)
    stair, day, units = _zones(floors[0], ensuites)
    multi = set(floors) != {0}
    if strategy == "l-shaped-wings":
        if multi:
            return _l_multi(floors, defaults, ensuites)
        if stair:
            raise PlanningError("STAIR_WITHOUT_UPPER_FLOOR")
        return [_l_shape(day, units, defaults, ensuites)]
    if strategy in ("courtyard-house", "u-shaped-court"):
        closed = strategy == "courtyard-house"
        if multi:
            return _court_multi(floors, defaults, ensuites, closed=closed)
        if stair:
            raise PlanningError("STAIR_WITHOUT_UPPER_FLOOR")
        return [_court(day, units, defaults, ensuites, closed=closed)]
    raise PlanningError("UNKNOWN_STRATEGY")


def _check_support(ground: FloorLayout, upper: FloorLayout) -> None:
    """Every upper-floor room must stand on ground-floor construction. No structure is invented for anything that
    oversails the court or the open side of a U, so such a layout is refused instead of drawn."""
    from app.architecture.planner import outline

    if not outline(ground).buffer(1e-6).contains(outline(upper)):
        raise PlanningError("UPPER_FLOOR_NOT_SUPPORTED")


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
    for upper in layouts[1:]:
        _check_support(layouts[0], upper)
    return layouts


# ------------------------------------------------------------------------------------------------ courtyard / U
COURT_FACING = ("diningRoom", "livingRoom", "study")


def _court_north(day: list[Space], closed: bool, limit: int = 2) -> list[Space]:
    """The far side of the courtyard is closed by up to two day rooms that look into it. The entrance room
    (living, or veranda) stays on the entrance side. Kitchen and dining together (functional pair, both lit from
    the court); otherwise dining or study, or the living room when a veranda can take the entrance."""
    if not closed:
        return []
    north: list[Space] = []
    entrance_ok = any(s.room_type == "veranda" for s in day)
    kinds = {s.room_type for s in day}
    wanted = ("diningRoom", "kitchen") if {"diningRoom", "kitchen"} <= kinds else COURT_FACING
    for kind in wanted:
        for s in day:
            if s.room_type == kind and len(north) < limit and s not in north and (kind != "livingRoom" or entrance_ok):
                north.append(s)
    return north


def _court_bands(spaces: list[Space], ensuites: dict[str, str], *, closed: bool, north_limit: int = 2):
    """Split one level's rooms into the four bands of the ring: (south, west, east, north, stair).

    The entrance room holds the south (entrance) side, the court-facing day rooms close the north side, and the
    remaining rooms are dealt onto the two side arms, bedrooms with their attached bathrooms kept together, so
    both arms carry rooms rather than one long wing and one empty gallery. The staircase is always the first room
    of the west arm, so it occupies the same rectangle on every level.
    """
    stair, day, units = _zones(spaces, ensuites)
    north = _court_north(day, closed, north_limit)
    rest = [s for s in day if s not in north]
    south = rest[:1]
    west, east = stair[:1], []
    for group in units + [[s] for s in rest[1:]]:
        (west if len(west) <= len(east) else east).extend(group)
    return south, west, east, north, stair


def _court_place(south, west, east, north, *, depths, width, court_d, top_arm, defaults, ensuites, level,
                 closed: bool, targets: dict, must: dict) -> tuple[FloorLayout, dict]:
    """Place one level on the shared ring geometry and report the length each band actually reached.

    Every level uses the same band depths, the same overall rectangle and the same court, so the court is one
    continuous void and upper rooms sit over ground rooms.
    """
    ds, dw, de, dn = depths
    c = defaults.corridorWidthM
    y0 = _r(ds + c)
    x_court = _r(dw + c)
    court_x1 = _r(width - de - c)
    placed: list[PlacedSpace] = []
    reached = {"south": 0.0, "west": 0.0, "east": 0.0, "north": 0.0}
    if south:
        w = _fit(south, ds, targets["south"], defaults, must=must["south"])
        reached["south"] = _r(sum(w))
        placed += _row(south, w, ds, 0.0, 0.0, axis="x", band="south")
    for side, rooms, depth, at in (("west", west, dw, 0.0), ("east", east, de, _r(width - de))):
        if not rooms:
            continue
        w = _fit(rooms, depth, targets[side], defaults, must=must[side])
        # The gallery runs the whole arm, so an arm that stops just short of its end would leave a scrap of
        # exterior wall at the corner: close that last step instead of drawing it.
        if 0.0 < top_arm - sum(w) < MIN_WALL_M:
            w = _fit(rooms, depth, top_arm, defaults, must=True)
            if sum(w) < top_arm - 1e-6:
                raise PlanningError("COURTYARD_ARM_TOO_SHORT")
        reached[side] = _r(sum(w))
        placed += _row(rooms, w, depth, y0, at, axis="y", band=side)
    if north:
        w = _fit(north, dn, targets["north"], defaults, must=must["north"])
        reached["north"] = _r(sum(w))
        placed += _row(north, w, dn, x_court, _r(y0 + court_d), axis="x", band="north")
    extra = [Rect(dw, y0, x_court, _r(y0 + top_arm)), Rect(_r(width - de - c), y0, _r(width - de), _r(y0 + top_arm))]
    placed.append(PlacedSpace(f"corridor-{level}", "hallway", Rect(0.0, ds, width, y0), "corridor", extra=tuple(extra)))
    court = Rect(x_court, y0, court_x1, _r(y0 + court_d))
    if court.w < COURTYARD_MIN_M - 1e-6 or court.d < COURTYARD_MIN_M - 1e-6:
        raise PlanningError("COURTYARD_TOO_SMALL")
    layout = FloorLayout(level, tuple(placed), Rect(0.0, 0.0, width, _r(y0 + top_arm)), courtyards=(court,),
                         ensuites=_pairs(placed, ensuites), footprint="COURTYARD" if closed else "U_SHAPED")
    return layout, reached


def _court_sizes(bands: dict[int, tuple], defaults: DesignDefaults):
    """Band depths, overall width, court depth and arm length shared by every level of the house."""
    c = defaults.corridorWidthM
    ds = max(band_depth(b[0], defaults) for b in bands.values())
    dw = max(band_depth(b[1], defaults) for b in bands.values())
    de = max(band_depth(b[2], defaults) for b in bands.values())
    dn = max(band_depth(b[3], defaults) for b in bands.values())
    need = {"south": max(sum(_widths(b[0], ds)) for b in bands.values()),
            "west": max(sum(_widths(b[1], dw)) for b in bands.values()),
            "east": max(sum(_widths(b[2], de)) for b in bands.values()),
            "north": max(sum(_widths(b[3], dn)) for b in bands.values())}
    court_w = max(COURTYARD_MIN_M, need["north"], need["south"] - dw - de - 2 * c)
    width = _r(dw + c + court_w + c + de)
    court_d = max(COURTYARD_MIN_M, max(need["west"], need["east"]) - dn)
    return (ds, dw, de, dn), width, court_d, _r(court_d + dn), need


def _court(day: list[Space], units: list[list[Space]], defaults: DesignDefaults, ensuites: dict[str, str],
           *, closed: bool) -> FloorLayout:
    if not units:
        raise PlanningError("COURTYARD_NEEDS_PRIVATE_WING")
    north = _court_north(day, closed)
    if closed and not north:
        raise PlanningError("COURTYARD_NOT_CLOSABLE")
    south = [s for s in day if s not in north]
    if not south:
        raise PlanningError("COURTYARD_NEEDS_ENTRANCE_ZONE")
    if len(units) < 2:
        raise PlanningError("COURTYARD_NEEDS_TWO_WINGS")
    half = (len(units) + 1) // 2
    west = [s for u in units[:half] for s in u]
    east = [s for u in units[half:] for s in u]
    bands = {0: (south, west, east, north)}
    depths, width, court_d, top_arm, _need = _court_sizes(bands, defaults)
    targets = {"south": width, "west": top_arm, "east": top_arm,
               "north": _r(width - depths[2] - 2 * defaults.corridorWidthM - depths[1])}
    must = {"south": False, "west": False, "east": False, "north": True}
    return _court_place(south, west, east, north, depths=depths, width=width, court_d=court_d, top_arm=top_arm,
                        defaults=defaults, ensuites=ensuites, level=0, closed=closed, targets=targets, must=must)[0]


def _court_multi(floors: dict[int, list[Space]], defaults: DesignDefaults, ensuites: dict[str, str],
                 *, closed: bool) -> list[FloorLayout]:
    """Multi-storey courtyard (WP04) and U-shaped (WP05) house: the same ring of rooms around the same open court
    on every level. The court is a single void open to the sky, so every floor declares it and no floor builds
    over it; the staircase heads the west arm on each level and therefore stacks exactly."""
    bands: dict[int, tuple] = {}
    for level in sorted(floors):
        south, west, east, north, stair = _court_bands(floors[level], ensuites, closed=closed, north_limit=1)
        if not stair:
            raise PlanningError("STAIR_REQUIRED_FOR_UPPER_FLOORS" if level == 0 else "STAIR_NOT_CONTINUOUS")
        if level == 0:
            if closed and not north:
                raise PlanningError("COURTYARD_NOT_CLOSABLE")
            if not south:
                raise PlanningError("COURTYARD_NEEDS_ENTRANCE_ZONE")
            if len(west) < 2 or not east:  # stair + at least one private unit on the west arm, one on the east
                raise PlanningError("COURTYARD_NEEDS_TWO_WINGS")
        elif not (west[1:] or east or south or north):
            raise PlanningError("UPPER_FLOOR_LAYOUT_UNSATISFIABLE")
        bands[level] = (south, west, east, north)
    depths, width, court_d, top_arm, need = _court_sizes(bands, defaults)
    stair_w = {lvl: _width_for(b[1][0], depths[1]) for lvl, b in bands.items()}
    if len(set(round(w, 6) for w in stair_w.values())) > 1:
        raise PlanningError("STAIR_NOT_CONTINUOUS")
    # The ground ring is stretched to carry every band any upper floor needs; the upper floors are then held
    # inside what the ground actually reached, so no room above stands on nothing.
    court_x = _r(width - depths[2] - 2 * defaults.corridorWidthM - depths[1])
    targets = {"south": max(need["south"], width), "west": top_arm, "east": top_arm, "north": court_x}
    ground, reached = _court_place(*bands[0], depths=depths, width=width, court_d=court_d, top_arm=top_arm,
                                   defaults=defaults, ensuites=ensuites, level=0, closed=closed,
                                   targets=targets, must=dict.fromkeys(targets, True))
    layouts = [ground]
    for lvl in sorted(bands)[1:]:
        natural = {"south": sum(_widths(bands[lvl][0], depths[0])), "west": sum(_widths(bands[lvl][1], depths[1])),
                   "east": sum(_widths(bands[lvl][2], depths[2])), "north": sum(_widths(bands[lvl][3], depths[3]))}
        if any(natural[b] > reached[b] + 1e-6 for b in natural):
            raise PlanningError("UPPER_FLOOR_LAYOUT_UNSATISFIABLE")
        upper, _ = _court_place(*bands[lvl], depths=depths, width=width, court_d=court_d, top_arm=top_arm,
                                defaults=defaults, ensuites=ensuites, level=lvl, closed=closed,
                                targets=dict(reached), must=dict.fromkeys(reached, True))
        _check_support(ground, upper)
        layouts.append(upper)
    return layouts
