"""Banded orthogonal floor planner with an explicit corridor (double-loaded spine).

Each floor is a rectangle split into three bands parallel to X:
  south band (y low, entrance side)  |  corridor (explicit hallway space)  |  north band.
Every room in a band spans the full band depth, so each room touches both the corridor (direct door, no
pass-through rooms) and an exterior wall (window access). Band rooms are stretched only to close the envelope;
the union of rooms + corridor equals the envelope, so no residual unnamed space exists.

Strategies decide which rooms go to which band and their order. They produce genuinely different room adjacency
graphs (checked independently by app.architecture.diversity), not translations of one layout.
"""
from dataclasses import dataclass
from uuid import UUID

from app.architecture.program import PRIVATE, PUBLIC, STRETCH_PRIORITY, DesignDefaults, Space

STRATEGIES = ("compact-family", "privacy-split", "open-living", "zoned-wings", "hall-entry")


@dataclass(frozen=True)
class Rect:
    x0: float
    y0: float
    x1: float
    y1: float

    @property
    def w(self) -> float:
        return self.x1 - self.x0

    @property
    def d(self) -> float:
        return self.y1 - self.y0

    @property
    def area(self) -> float:
        return self.w * self.d

    def moved(self, dx: float, dy: float) -> "Rect":
        return Rect(self.x0 + dx, self.y0 + dy, self.x1 + dx, self.y1 + dy)


@dataclass(frozen=True)
class PlacedSpace:
    key: str  # slot id, or a synthetic key for generated circulation
    room_type: str
    rect: Rect
    band: str  # "south" | "north" | "corridor" | "west" | "east"
    master: bool = False
    extra: tuple["Rect", ...] = ()  # further rectangles of a compound space (L/U corridors); seams carry no wall

    @property
    def rects(self) -> tuple["Rect", ...]:
        return (self.rect, *self.extra)

    @property
    def area(self) -> float:
        return sum(r.area for r in self.rects)

    @property
    def slot_id(self) -> UUID | None:
        try:
            return UUID(self.key)
        except ValueError:
            return None


@dataclass(frozen=True)
class FloorLayout:
    level: int
    spaces: tuple[PlacedSpace, ...]
    envelope: Rect  # bounding rectangle of the footprint
    courtyards: tuple[Rect, ...] = ()  # declared open voids enclosed or embraced by the building (not floor area)
    ensuites: tuple[tuple[str, str], ...] = ()  # (bathroom key, bedroom key): door from the bedroom only
    footprint: str = "RECTANGULAR"  # RECTANGULAR | L_SHAPED | COURTYARD | U_SHAPED | LINEAR (classification)
    access: str = "corridor"  # corridor: every room off the corridor; zoned: off the hall or the living hub


class PlanningError(Exception):
    pass


def _r(value: float) -> float:
    return round(value, 3)


def _order(spaces: list[Space], order: tuple[str, ...]) -> list[Space]:
    rank = {t: i for i, t in enumerate(order)}
    return sorted(spaces, key=lambda s: (rank.get(s.room_type, len(rank)), not s.master, str(s.slot_id)))


def assign_bands(strategy: str, spaces: list[Space], has_entrance: bool) -> tuple[list[Space], list[Space]]:
    """Return (south, north) ordered from x=0. The staircase, when present, is always first in the north band."""
    stair = [s for s in spaces if s.room_type == "staircase"]
    rest = [s for s in spaces if s.room_type != "staircase"]
    public = [s for s in rest if s.zone == PUBLIC]
    private = [s for s in rest if s.zone == PRIVATE]
    baths = [s for s in rest if s.room_type == "bathroom"]
    service = [s for s in rest if s.zone not in (PUBLIC, PRIVATE) and s.room_type != "bathroom"]

    if strategy == "compact-family":
        # Public + kitchen at the entrance; bedrooms then bathrooms behind (wet core above the kitchen side).
        south = _order(public + service, ("veranda", "garage", "livingRoom", "diningRoom", "kitchen", "utility", "storeRoom"))
        north = _order(private, ("bedroom", "study", "balcony")) + baths
    elif strategy == "privacy-split":
        # Bedroom suites at opposite ends with the bathrooms between them; living centred on the entrance side.
        beds = _order(private, ("bedroom", "study", "balcony"))
        half = (len(beds) + 1) // 2
        north = beds[:half] + baths + beds[half:]
        pub = _order(public, ("livingRoom", "veranda", "garage", "diningRoom"))
        svc = _order(service, ("kitchen", "utility", "storeRoom"))
        dining = [s for s in pub if s.room_type == "diningRoom"]
        others = [s for s in pub if s.room_type != "diningRoom"]
        south = svc[:1] + dining + others + svc[1:]
    elif strategy == "open-living":
        # Living -> dining -> kitchen as one open public/service run, bathrooms clustered with the kitchen (wet
        # services together); the private band holds only bedrooms and study.
        south = _order(public, ("veranda", "garage", "livingRoom", "diningRoom")) + _order(service, ("kitchen", "utility", "storeRoom")) + baths
        north = _order(private, ("study", "bedroom", "balcony"))
    elif strategy == "zoned-wings":
        # Day wing at one end and night wing at the other, each spanning both sides of the corridor.
        day_front = _order(public, ("livingRoom", "veranda", "garage", "diningRoom"))
        day_back = _order(service, ("kitchen", "utility", "storeRoom"))
        beds = _order(private, ("bedroom", "study", "balcony"))
        half = len(beds) // 2
        south = day_front + beds[:half] + baths[1:]
        north = day_back + baths[:1] + beds[half:]
    elif strategy == "hall-entry":
        # Entry hall at the end of the corridor; sleeping rooms on the front band, living and kitchen behind.
        south = _order(private, ("bedroom", "study", "balcony")) + baths
        north = _order(public, ("livingRoom", "diningRoom", "veranda", "garage")) + _order(service, ("kitchen", "utility", "storeRoom"))
        if not has_entrance:
            north, south = south, north
    else:
        raise PlanningError("UNKNOWN_STRATEGY")

    north = stair + north
    if not has_entrance and not south and len(north) > 1:
        south, north = north[len(stair) + 1:], north[: len(stair) + 1]
    flexible = ("storeRoom", "utility", "study") if strategy == "open-living" else ("bathroom", "storeRoom", "utility", "study")
    return _balance(south, north, bool(stair), flexible)


def _band_length(spaces: list[Space], depth: float) -> float:
    return sum(_width_for(s, depth) for s in spaces)


def _balance(south: list[Space], north: list[Space], pinned_stair: bool, flexible: tuple[str, ...]) -> tuple[list[Space], list[Space]]:
    """Move flexible rooms (never the stair or the entrance room) to the shorter band until lengths are close."""
    if not south and len(north) > 1:
        south, north = [north[-1]], north[:-1]
    if not north and len(south) > 1:
        north, south = [south[-1]], south[:-1]
    for _ in range(8):
        ds = band_depth(south) if south else 0.0
        dn = band_depth(north) if north else 0.0
        ls, ln = _band_length(south, ds), _band_length(north, dn)
        longer, shorter = (south, north) if ls > ln else (north, south)
        gap = abs(ls - ln)
        movable = [s for s in longer if s.room_type in flexible]
        if longer is north and pinned_stair:
            movable = [s for s in movable if s.room_type != "staircase"]
        if not movable or gap < 2.0:
            break
        candidate = movable[-1]
        if _width_for(candidate, ds if shorter is south else dn) * 2 > gap + 0.6:
            break
        longer.remove(candidate)
        shorter.append(candidate)
    return south, north


def band_depth(spaces: list[Space], defaults: DesignDefaults = DesignDefaults()) -> float:
    if not spaces:
        return 0.0
    need = max(s.min_w if s.room_type == "staircase" else min(s.min_d, s.min_w) for s in spaces)
    want = max(s.pref_d if s.room_type != "staircase" else s.min_d for s in spaces)
    return _r(max(need, min(want, defaults.maxBandDepthM)))


def _width_for(space: Space, depth: float) -> float:
    if space.room_type == "staircase":
        return space.min_w
    # Orientation: the side along the corridor must respect the minimum of the other side when depth is short.
    along_min = space.min_w if depth + 1e-9 >= space.min_d else space.min_d
    width = max(along_min, space.pref_area / depth if depth > 0 else along_min)
    if space.max_w is not None and space.max_w >= along_min:
        width = min(width, max(space.max_w, space.max_d or 0.0))
    return _r(max(width, along_min))


def _stretch(spaces: list[Space], widths: list[float], target: float, defaults: DesignDefaults, *, must_reach: bool = False) -> list[float]:
    """Grow living/sleeping rooms (never wet or service rooms) towards the target length, within each room's cap.

    Whatever cannot be absorbed stays outside the building as a notch (L-shaped footprint) rather than inflating a
    bathroom or store into an oversized room.
    """
    surplus = round(target - sum(widths), 6)
    if surplus <= 1e-9:
        return widths
    widths = list(widths)
    for room_type in STRETCH_PRIORITY:
        idx = [i for i, s in enumerate(spaces) if s.room_type == room_type]
        share = surplus / len(idx) if idx else 0.0
        for i in idx:
            if surplus <= 1e-9:
                break
            space = spaces[i]
            cap = widths[i] * defaults.maxStretchRatio if not must_reach else float("inf")
            if space.max_w is not None:
                cap = min(cap, max(space.max_w, space.max_d or 0.0, widths[i]))
            add = _r(min(share if i != idx[-1] else surplus, cap - widths[i], surplus))
            if add > 0:
                widths[i] = _r(widths[i] + add)
                surplus = round(surplus - add, 6)
    if must_reach and surplus > 1e-6:
        raise PlanningError("UPPER_FLOOR_LAYOUT_UNSATISFIABLE")
    return widths


RECESSABLE = frozenset({"bathroom", "storeRoom", "utility"})
RECESS_MIN_M = 0.9


def room_depth(space: Space, depth: float, recess: bool) -> float:
    """Depth a room actually takes in its band. Shallow service rooms on the top storey stop short of the
    exterior wall (anchored to the corridor), leaving an outdoor service recess instead of an oversized room."""
    if recess and space.room_type in RECESSABLE:
        own = _r(max(space.min_d, space.pref_d))
        if depth - own >= RECESS_MIN_M:
            return own
    return depth


def band_widths(spaces: list[Space], depth: float, recess: bool = False) -> list[float]:
    return [_width_for(s, room_depth(s, depth, recess)) for s in spaces]


def plan_floors(strategy: str, floors: dict[int, list[Space]], defaults: DesignDefaults,
                ensuites: dict[str, str] | None = None) -> list[FloorLayout]:
    """Plan every floor with shared band depths (walls stack).

    The shorter band keeps (almost) its natural length: it may stretch by at most `bandStretchLimit`, and the rest
    becomes an outdoor notch, giving an L-shaped footprint instead of oversized rooms. Upper-floor bands never
    exceed the ground-floor band below them, so upper floors are always supported by the ground floor.
    """
    ensuites = ensuites or {}
    bands = {level: group_ensuites(*assign_bands(strategy, spaces, level == 0), ensuites) for level, spaces in floors.items()}
    ds = max(band_depth(s, defaults) for s, _ in bands.values())
    dn = max(band_depth(n, defaults) for _, n in bands.values())
    if ds <= 0 or dn <= 0:
        raise PlanningError("ROOM_PROGRAM_SIZE_UNSUPPORTED")
    if len(bands) > 1:
        bands = _repack_upper_floors(bands, ds, dn)
        ds = max(band_depth(s, defaults) for s, _ in bands.values())
        dn = max(band_depth(n, defaults) for _, n in bands.values())
    c = defaults.corridorWidthM
    top = max(bands)
    raw = {level: (band_widths(s, ds, level == top), band_widths(n, dn, level == top)) for level, (s, n) in bands.items()}
    natural = {level: (_r(sum(ws)), _r(sum(wn))) for level, (ws, wn) in raw.items()}
    ground_s = max(v[0] for v in natural.values())
    ground_n = max(v[1] for v in natural.values())
    layouts: list[FloorLayout] = []
    for level in sorted(bands):
        south, north = bands[level]
        ls, ln = (ground_s, ground_n) if level == 0 else natural[level]
        longest = max(ls, ln)
        # stretch the shorter band towards the longer one, within the limit (and never past the ground band)
        cap_s, cap_n = (longest, longest) if level == 0 else (ground_s, ground_n)
        # (a notch narrower than a usable outdoor strip is never left: the stretch limit is waived for it)
        if ls < longest:
            ls = _r(min(longest, max(ls * defaults.bandStretchLimit, longest if longest - ls < 0.6 else 0.0), cap_s))
        if ln < longest:
            ln = _r(min(longest, max(ln * defaults.bandStretchLimit, longest if longest - ln < 0.6 else 0.0), cap_n))
        # The ground band must physically reach the upper band above it (support), even past the usual cap.
        upper_s = max((natural[l][0] for l in natural if l > 0), default=0.0)
        upper_n = max((natural[l][1] for l in natural if l > 0), default=0.0)
        if level == 0 and (upper_s > sum(raw[0][0]) + 1e-6 and not south or upper_n > sum(raw[0][1]) + 1e-6 and not north):
            raise PlanningError("UPPER_FLOOR_LAYOUT_UNSATISFIABLE")
        ws = _stretch(south, raw[level][0], ls, defaults, must_reach=level == 0 and upper_s > sum(raw[0][0]) + 1e-6) if south else []
        wn = _stretch(north, raw[level][1], ln, defaults, must_reach=level == 0 and upper_n > sum(raw[0][1]) + 1e-6) if north else []
        # Close any sub-0.3m residual step between bands so the corridor never exposes an ENVELOPE_SLIVER.
        end_s, end_n = _r(sum(ws)), _r(sum(wn))
        if south and end_s < end_n and 1e-6 < round(end_n - end_s, 6) < 0.3 and end_n <= cap_s + 1e-6:
            if any(s.room_type in STRETCH_PRIORITY for s in south):
                ws = _stretch(south, ws, end_n, defaults, must_reach=True)
        elif north and end_n < end_s and 1e-6 < round(end_s - end_n, 6) < 0.3 and end_s <= cap_n + 1e-6:
            if any(s.room_type in STRETCH_PRIORITY for s in north):
                wn = _stretch(north, wn, end_s, defaults, must_reach=True)
        placed: list[PlacedSpace] = []
        x = 0.0
        for space, w in zip(south, ws):
            depth = room_depth(space, ds, level == top)
            placed.append(PlacedSpace(str(space.slot_id), space.room_type, Rect(_r(x), _r(ds - depth), _r(x + w), ds), "south", space.master))
            x += w
        x = 0.0
        y_north = _r(ds + c)
        for space, w in zip(north, wn):
            depth = room_depth(space, dn, level == top)
            placed.append(PlacedSpace(str(space.slot_id), space.room_type, Rect(_r(x), y_north, _r(x + w), _r(y_north + depth)), "north", space.master))
            x += w
        length = _r(max(sum(ws), sum(wn)))
        placed.append(PlacedSpace(f"corridor-{level}", "hallway", Rect(0.0, ds, length, y_north), "corridor"))
        keys = {p.key for p in placed}
        pairs = tuple(sorted((b, d) for b, d in ensuites.items() if b in keys and d in keys))
        layouts.append(FloorLayout(level, tuple(placed), Rect(0.0, 0.0, length, _r(ds + c + dn)), ensuites=pairs,
                                   footprint="RECTANGULAR"))
    return layouts


def _repack_upper_floors(bands, ds: float, dn: float):
    """Fit each upper floor's rooms into the ground floor's band lengths (first-fit decreasing).

    The staircase stays first in the north band (it aligns with the ground stair). Rooms that do not fit go to
    the band whose ground rooms can grow (living/sleeping rooms), so the ground floor is stretched to carry them.
    """
    ground_s, ground_n = bands[0]
    cap_s = _band_length(ground_s, ds)
    cap_n = _band_length(ground_n, dn)
    grow_s = any(s.room_type in STRETCH_PRIORITY for s in ground_s)
    grow_n = any(s.room_type in STRETCH_PRIORITY for s in ground_n)
    out = {0: bands[0]}
    for level in sorted(l for l in bands if l > 0):
        south, north = bands[level]
        stair = [s for s in north + south if s.room_type == "staircase"]
        rooms = sorted((s for s in south + north if s.room_type != "staircase"),
                       key=lambda s: (-max(_width_for(s, ds), _width_for(s, dn)), s.room_type, str(s.slot_id)))
        new_s: list[Space] = []
        new_n: list[Space] = list(stair)
        for room in rooms:
            left_s = cap_s - _band_length(new_s, ds) - _width_for(room, ds)
            left_n = cap_n - _band_length(new_n, dn) - _width_for(room, dn)
            if left_s >= -1e-6 or left_n >= -1e-6:
                (new_s if left_s >= left_n else new_n).append(room)
            elif grow_s or not grow_n:
                new_s.append(room)
            else:
                new_n.append(room)
        if not new_s and len(new_n) > len(stair) + 1:
            new_s.append(new_n.pop())
        # keep the strategy's zoning order inside each band
        order = {id(s): i for i, s in enumerate(south + north)}
        out[level] = (sorted(new_s, key=lambda s: order[id(s)]),
                      list(stair) + sorted((s for s in new_n if s.room_type != "staircase"), key=lambda s: order[id(s)]))
    return out


def outline(layout: FloorLayout):
    """Exact footprint polygon (rectangle or L/T shape) as the union of all spaces."""
    from shapely.geometry import box
    from shapely.ops import unary_union

    return unary_union([box(r.x0, r.y0, r.x1, r.y1) for s in layout.spaces for r in s.rects])


def group_ensuites(south: list, north: list, pairs: dict[str, str]) -> tuple[list, list]:
    """Move every attached bathroom directly after its bedroom, in the bedroom's band (shared wall => en-suite door)."""
    if not pairs:
        return south, north
    baths = {str(s.slot_id): s for s in south + north if str(s.slot_id) in pairs}
    south = [s for s in south if str(s.slot_id) not in baths]
    north = [s for s in north if str(s.slot_id) not in baths]
    for band in (south, north):
        i = 0
        while i < len(band):
            bed = str(band[i].slot_id)
            for bath_key, bed_key in sorted(pairs.items()):
                if bed_key == bed and bath_key in baths:
                    band.insert(i + 1, baths.pop(bath_key))
                    i += 1
            i += 1
    for bath in baths.values():  # bedroom on another floor: keep the bath with the night band
        north.append(bath)
    return south, north
