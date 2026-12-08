"""Architectural concept generation engine (architectural-intelligence v2).

Pipeline: space programme -> per-strategy banded floor plans with explicit corridor -> building envelope fitted
inside the buildable region (envelope + exterior wall face, never room containment alone) -> canonical wall
network -> doors/windows -> furniture feasibility -> independent quality gate -> topology diversity -> ranking.

The output is 0.1-draft PlanGeometry (unchanged contract): rooms, shared canonical walls with exterior/interior
thickness classes, and openings. Hallways are explicit rooms of type "hallway"; nothing is residual space.
Fewer than three acceptable, meaningfully different concepts is an honest NEEDS_REVIEW, never padding.
"""
from dataclasses import dataclass, field
from typing import Callable

from app.architecture.assessment import QualityReport, adjacency_signature, assess_quality, topology_distance, MIN_TOPOLOGY_DISTANCE
from app.architecture.furniture import ROOM_SETS, furnish
from app.architecture.openings import plan_openings, swing_zone
from app.architecture.planner import STRATEGIES, FloorLayout, PlanningError, Rect, outline, plan_floors
from app.architecture.program import SIZING_LEVELS, DesignDefaults, build_programme, scaled
from app.architecture.walls import build_walls, check_wall_network
from app.architecture.wings import FOOTPRINT_OF, WING_STRATEGIES, plan_wings
from app.architecture.zoned import ZONED_STRATEGIES, plan_zoned

ALL_STRATEGIES = ZONED_STRATEGIES + STRATEGIES + WING_STRATEGIES

ENGINE_VERSION = "bm-architectural-engine/2"
ROOM_LABELS = {
    "bedroom": "Bedroom", "livingRoom": "Living room", "kitchen": "Kitchen", "bathroom": "Bathroom",
    "diningRoom": "Dining room", "study": "Study", "utility": "Utility", "veranda": "Veranda", "garage": "Garage",
    "storeRoom": "Store room", "balcony": "Balcony", "staircase": "Staircase", "hallway": "Hallway",
}
FIT_STEP_M = 0.25


@dataclass
class Concept:
    strategy: str
    floors: list[dict]
    quality: QualityReport
    signature: tuple
    warnings: list[str] = field(default_factory=list)
    footprint: str = "RECTANGULAR"
    grossM2: float = 0.0
    courtyards: list[list[tuple[float, float]]] = field(default_factory=list)  # site coordinates, closed rings
    sizing: float = 1.0
    slot_of_room: dict[str, str] = field(default_factory=dict)  # room id -> requirement slot id
    furniture_missing: int = 0
    furniture_required: int = 0


@dataclass
class EngineResult:
    concepts: list[Concept]
    failure: str | None
    rejected: dict[str, str]
    assumptions: list[str]
    ranked: list[Concept] = field(default_factory=list)  # every valid, mutually distinct concept, best first


@dataclass(frozen=True)
class EnginePreferences:
    """Requirement-derived steering (V3). Defaults reproduce the V2 engine exactly."""
    strategies: tuple[str, ...] = STRATEGIES
    ensuites: tuple[tuple[str, str], ...] = ()  # (bathroom slot id, bedroom slot id)
    preferredFootprints: tuple[str, ...] = ()
    targetGrossM2: float | None = None
    economy: bool = False  # budget preference: smallest sizing that satisfies the programme


def _plan(strategy: str, floors, defaults: DesignDefaults, ensuites: dict[str, str], region=None) -> list:
    """Candidate layouts for one strategy, best first. The corridor strategies have exactly one."""
    if strategy in ZONED_STRATEGIES:
        return plan_zoned(strategy, floors, defaults, ensuites, region)
    if strategy in WING_STRATEGIES:
        return [plan_wings(strategy, floors, defaults, ensuites)]
    return [plan_floors(strategy, floors, defaults, ensuites)]


def _gross(layouts, exterior_wall: float) -> float:
    return sum(outline(l).buffer(exterior_wall / 2, join_style="mitre").area for l in layouts)


def _footprint_class(layout: FloorLayout) -> str:
    if layout.footprint != "RECTANGULAR":
        return layout.footprint
    shape = outline(layout)
    return "RECTANGULAR" if abs(shape.area - shape.envelope.area) < 1e-6 else "STEPPED"


def _transform(rotate: bool, depth: float, dx: float, dy: float):
    if rotate:  # 90 degrees counter-clockwise, then translate
        return lambda x, y: (round(depth - y + dx, 4), round(x + dy, 4))
    return lambda x, y: (round(x + dx, 4), round(y + dy, 4))


def fit_envelope(buildable, layout: FloorLayout, exterior_wall: float):
    """Find a deterministic placement of the footprint, grown to the outer wall face, inside the buildable region.

    Preference: the original orientation before the rotated one; then the lowest Y (entrance side towards the
    parcel's lower edge) and the most central X. Returns (rotate, dx, dy) or None.
    """
    from shapely import affinity
    from shapely.prepared import prep

    region = prep(buildable)
    minx, miny, maxx, maxy = buildable.bounds
    envelope = layout.envelope
    outer = outline(layout).buffer(exterior_wall / 2, join_style="mitre")
    half = exterior_wall / 2
    for rotate in (False, True):
        shape = affinity.rotate(outer, 90, origin=(0, 0)) if rotate else outer
        if rotate:
            shape = affinity.translate(shape, xoff=envelope.d)
        sx0, sy0, sx1, sy1 = shape.bounds
        w, d = sx1 - sx0, sy1 - sy0
        if w > maxx - minx + 1e-9 or d > maxy - miny + 1e-9:
            continue
        centre_x = (minx + maxx) / 2
        xs = []
        x = minx
        while x + w <= maxx + 1e-9:
            xs.append(round(x, 4))
            x += FIT_STEP_M
        xs.sort(key=lambda v: (abs(v + w / 2 - centre_x), v))
        y = miny
        while y + d <= maxy + 1e-9:
            for x0 in xs:
                if region.covers(affinity.translate(shape, xoff=x0 - sx0, yoff=y - sy0)):
                    return rotate, round(x0 - sx0, 4), round(y - sy0, 4)
            y += FIT_STEP_M
    del half
    return None


def _floor_geometry(layout: FloorLayout, fn, defaults: DesignDefaults, make_id: Callable[..., str], ground: bool):
    walls = build_walls(layout)
    problems = check_wall_network(layout, walls)
    openings, opening_problems = plan_openings(layout, walls, ground, defaults.minDoorWidthM)
    spaces = {s.key: s for s in layout.spaces}
    wall_ids = [make_id(layout.level, "wall", i) for i in range(len(walls))]
    wall_docs = []
    for i, w in enumerate(walls):
        (sx, sy), (ex, ey) = fn(*w.start), fn(*w.end)
        wall_docs.append({"id": wall_ids[i], "start": {"x": sx, "y": sy}, "end": {"x": ex, "y": ey},
                          "thickness": defaults.exteriorWallM if w.exterior else defaults.interiorWallM})
    counters: dict[str, int] = {}
    rooms = []
    for space in sorted(layout.spaces, key=lambda s: (s.band, s.rect.x0, s.key)):
        counters[space.room_type] = counters.get(space.room_type, 0) + 1
        if space.extra:
            from shapely.geometry import box
            from shapely.geometry.polygon import orient
            from shapely.ops import unary_union

            shape = orient(unary_union([box(q.x0, q.y0, q.x1, q.y1) for q in space.rects]).simplify(0), 1.0)
            ring = [fn(x, y) for x, y in list(shape.exterior.coords)[:-1]]
        else:
            r = space.rect
            ring = [fn(r.x0, r.y0), fn(r.x1, r.y0), fn(r.x1, r.y1), fn(r.x0, r.y1)]
        ring.append(ring[0])
        label = ROOM_LABELS.get(space.room_type, space.room_type)
        same = sum(1 for s in layout.spaces if s.room_type == space.room_type)
        rooms.append({
            "id": make_id(layout.level, "room", space.key),
            "name": f"{label} {counters[space.room_type]}" if same > 1 else label,
            "type": space.room_type,
            "polygon": [{"x": x, "y": y} for x, y in ring],
            "wallIds": [wall_ids[i] for i, w in enumerate(walls) if space.key in w.rooms],
        })
    opening_docs = [{"id": make_id(layout.level, o.kind, i), "type": o.kind, "wallId": wall_ids[o.wall],
                     "offset": o.offset, "width": o.width} for i, o in enumerate(openings)]
    # Furniture feasibility in planner coordinates (independent of the site transform).
    missing = required = 0
    for space in layout.spaces:
        blocked = [z for o in openings if o.kind == "door" and o.serves == space.key
                   for z in [swing_zone(o, walls[o.wall], spaces)] if z is not None]
        _, miss = furnish(space.room_type, space.rect, defaults.interiorWallM / 2, blocked, space.master)
        required += sum(1 for _, req in ROOM_SETS.get(space.room_type, ()) if req)
        missing += len(miss)
    floor = {"id": make_id(layout.level, "floor"), "level": layout.level, "rooms": rooms, "walls": wall_docs, "openings": opening_docs}
    slots = {make_id(layout.level, "room", s.key): s.key for s in layout.spaces if s.slot_id is not None}
    return floor, problems + opening_problems, missing, required, slots


def _choose_sizing(strategy, programme, buildable, defaults, ensuites, prefs: EnginePreferences):
    """Largest sizing that fits (V2). With a target area or economy budget, the fitting sizing closest to the
    target (economy: the smallest) is chosen instead. Returns (layouts, placement, sizing) or raises."""
    options = []
    minx, miny, maxx, maxy = buildable.bounds
    region = (maxx - minx, maxy - miny)
    failure = None
    layouts = None
    for sizing in SIZING_LEVELS:
        try:
            candidates = _plan(strategy, scaled(programme, sizing).floors, defaults, ensuites, region)
        except PlanningError as error:
            failure = error
            continue
        for layouts in candidates:
            ground = next(l for l in layouts if l.level == 0)
            placement = fit_envelope(buildable, ground, defaults.exteriorWallM)
            if placement is not None:
                options.append((layouts, placement, sizing))
                break
        if options and prefs.targetGrossM2 is None and not prefs.economy:
            break
    if layouts is None:
        raise failure
    if not options:
        return layouts, None, SIZING_LEVELS[-1]
    if prefs.economy:
        return options[-1]
    if prefs.targetGrossM2 is not None:
        return min(options, key=lambda o: (abs(_gross(o[0], defaults.exteriorWallM) - prefs.targetGrossM2), -o[2]))
    return options[0]


def choose_three(ranked: list, preferred: tuple[str, ...], facts) -> list:
    """Offer three: the customer's preferred footprint first, then the zoned layouts (compact, balanced,
    spacious), then the best remaining ones, a different footprint before a second of the same kind."""
    wanted = [c for c in ranked if facts(c)[1] in preferred][:1 if len(preferred) else 0]
    zoned = sorted((c for c in ranked if facts(c)[0] in ZONED_STRATEGIES and c not in wanted),
                   key=lambda c: ZONED_STRATEGIES.index(facts(c)[0]))
    kept = (wanted + zoned)[:3]
    seen = {facts(c)[1] for c in kept}
    rest = sorted((c for c in ranked if c not in kept), key=lambda c: -facts(c)[2])
    for concept in rest:
        if len(kept) < 3 and facts(concept)[1] not in seen:
            kept.append(concept)
            seen.add(facts(concept)[1])
    for concept in rest:
        if len(kept) < 3 and concept not in kept:
            kept.append(concept)
    return kept


def generate_concepts(*, slots, buildable, defaults: DesignDefaults = DesignDefaults(),
                      id_factory: Callable[[str], Callable[..., str]], cancelled: Callable[[], bool] = lambda: False,
                      preferences: EnginePreferences = EnginePreferences()) -> EngineResult:
    programme = build_programme(slots)
    if 0 not in programme.floors:
        return EngineResult([], "ROOM_PROGRAM_SIZE_UNSUPPORTED", {}, programme.assumptions)
    ensuites = dict(preferences.ensuites)
    kept: list[Concept] = []
    valid: list[Concept] = []
    rejected: dict[str, str] = {}
    for strategy in preferences.strategies:
        if cancelled():
            return EngineResult([], "GENERATION_CANCELLED", rejected, programme.assumptions)
        try:
            layouts, placement, sizing = _choose_sizing(strategy, programme, buildable, defaults, ensuites, preferences)
        except PlanningError as error:
            rejected[strategy] = str(error)
            continue
        ground = next(l for l in layouts if l.level == 0)
        if layouts is None:
            continue
        if placement is None:
            rejected[strategy] = "BUILDABLE_AREA_INSUFFICIENT"
            if len(programme.floors) > 1:  # does the ground floor fit on its own? then the upper floors are the problem
                try:
                    ground_only = _plan(strategy, {0: scaled(programme, 0.0).floors[0]}, defaults, ensuites)[0][0]
                    if fit_envelope(buildable, ground_only, defaults.exteriorWallM) is not None:
                        rejected[strategy] = "UPPER_FLOOR_LAYOUT_UNSATISFIABLE"
                except PlanningError:
                    pass
            continue
        rotate, dx, dy = placement
        fn = _transform(rotate, ground.envelope.d, dx, dy)
        make_id = id_factory(strategy)
        floors, problems, missing, required, slot_map = [], [], 0, 0, {}
        for layout in layouts:
            floor, p, m, r, sm = _floor_geometry(layout, fn, defaults, make_id, layout.level == 0)
            slot_map.update(sm)
            floors.append(floor)
            problems += p
            missing += m
            required += r
        soft = ("ROOM_WITHOUT_EXTERNAL_WINDOW", "ATTACHED_BATHROOM_NOT_ACHIEVED")
        blocking = [p for p in problems if p not in soft]
        if blocking:
            rejected[strategy] = blocking[0]
            continue
        quality = assess_quality({"floors": floors}, furniture_missing=missing, furniture_required=required,
                                 gate_net_to_gross=defaults.minNetToGross, gate_circulation=defaults.maxCirculationShare)
        if quality.blocking:
            rejected[strategy] = quality.blocking[0]
            continue
        signature = adjacency_signature({"floors": floors})
        warnings = sorted(set(quality.warnings + [p for p in problems if p in soft]))
        courts = [[fn(x, y) for x, y in ((c.x0, c.y0), (c.x1, c.y0), (c.x1, c.y1), (c.x0, c.y1), (c.x0, c.y0))]
                  for c in ground.courtyards]
        valid.append(Concept(strategy, floors, quality, signature, warnings, _footprint_class(ground),
                             round(_gross(layouts, defaults.exteriorWallM), 4), courts, sizing, slot_map, missing, required))
    # Best quality first (customer-preferred footprints ahead); a concept is kept only if its room topology differs
    # meaningfully from every kept one. Distinct footprint classes are taken before a second of the same class.
    order = list(preferences.strategies)
    ranked_all = sorted(valid, key=lambda c: (c.footprint not in preferences.preferredFootprints,
                                              -round(c.quality.total, 6), order.index(c.strategy)))
    v2 = preferences.strategies == STRATEGIES
    distinct: list[Concept] = []
    for concept in ranked_all:
        same = [c for c in distinct if topology_distance(concept.signature, c.signature) < MIN_TOPOLOGY_DISTANCE]
        # V3: a different building footprint is itself a meaningful difference (WP02 2.4).
        if same and (v2 or any(c.footprint == concept.footprint for c in same)):
            rejected[concept.strategy] = "NOT_MEANINGFULLY_DISTINCT"
        else:
            distinct.append(concept)
    if preferences.strategies == STRATEGIES:  # V2: unchanged selection
        kept = distinct[:3]
    else:
        kept = choose_three(distinct, preferences.preferredFootprints,
                            lambda c: (c.strategy, c.footprint, c.quality.total))
    ranked = kept + [c for c in distinct if c not in kept]
    failure = None
    if len(kept) < 3:
        reasons = set(rejected.values())
        if kept or "NOT_MEANINGFULLY_DISTINCT" in reasons:
            failure = "INSUFFICIENT_DIVERSITY"
        elif reasons == {"BUILDABLE_AREA_INSUFFICIENT"}:
            failure = "BUILDABLE_AREA_INSUFFICIENT"
        elif reasons and reasons <= {"BUILDABLE_AREA_INSUFFICIENT", "UPPER_FLOOR_LAYOUT_UNSATISFIABLE"}:
            failure = "UPPER_FLOOR_LAYOUT_UNSATISFIABLE"
        else:
            failure = sorted(reasons)[0] if reasons else "GENERATION_FAILED"
    return EngineResult(kept, failure, rejected, programme.assumptions, ranked)
