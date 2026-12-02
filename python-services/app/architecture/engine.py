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


@dataclass
class EngineResult:
    concepts: list[Concept]
    failure: str | None
    rejected: dict[str, str]
    assumptions: list[str]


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
    openings, opening_problems = plan_openings(layout, walls, ground)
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
    return floor, problems + opening_problems, missing, required


def generate_concepts(*, slots, buildable, defaults: DesignDefaults = DesignDefaults(),
                      id_factory: Callable[[str], Callable[..., str]], cancelled: Callable[[], bool] = lambda: False) -> EngineResult:
    programme = build_programme(slots)
    if 0 not in programme.floors:
        return EngineResult([], "ROOM_PROGRAM_SIZE_UNSUPPORTED", {}, programme.assumptions)
    kept: list[Concept] = []
    valid: list[Concept] = []
    rejected: dict[str, str] = {}
    for strategy in STRATEGIES:
        if cancelled():
            return EngineResult([], "GENERATION_CANCELLED", rejected, programme.assumptions)
        layouts = placement = None
        for sizing in SIZING_LEVELS:  # largest sizing that fits the buildable region wins
            try:
                layouts = plan_floors(strategy, scaled(programme, sizing).floors, defaults)
            except PlanningError as error:
                rejected[strategy] = str(error)
                layouts = None
                break
            ground = next(l for l in layouts if l.level == 0)
            placement = fit_envelope(buildable, ground, defaults.exteriorWallM)
            if placement is not None:
                break
        if layouts is None:
            continue
        if placement is None:
            rejected[strategy] = "BUILDABLE_AREA_INSUFFICIENT"
            if len(programme.floors) > 1:  # does the ground floor fit on its own? then the upper floors are the problem
                try:
                    ground_only = plan_floors(strategy, {0: scaled(programme, 0.0).floors[0]}, defaults)[0]
                    if fit_envelope(buildable, ground_only, defaults.exteriorWallM) is not None:
                        rejected[strategy] = "UPPER_FLOOR_LAYOUT_UNSATISFIABLE"
                except PlanningError:
                    pass
            continue
        rotate, dx, dy = placement
        fn = _transform(rotate, ground.envelope.d, dx, dy)
        make_id = id_factory(strategy)
        floors, problems, missing, required = [], [], 0, 0
        for layout in layouts:
            floor, p, m, r = _floor_geometry(layout, fn, defaults, make_id, layout.level == 0)
            floors.append(floor)
            problems += p
            missing += m
            required += r
        blocking = [p for p in problems if p != "ROOM_WITHOUT_EXTERNAL_WINDOW"]
        if blocking:
            rejected[strategy] = blocking[0]
            continue
        quality = assess_quality({"floors": floors}, furniture_missing=missing, furniture_required=required,
                                 gate_net_to_gross=defaults.minNetToGross, gate_circulation=defaults.maxCirculationShare)
        if quality.blocking:
            rejected[strategy] = quality.blocking[0]
            continue
        signature = adjacency_signature({"floors": floors})
        warnings = sorted(set(quality.warnings + [p for p in problems if p == "ROOM_WITHOUT_EXTERNAL_WINDOW"]))
        valid.append(Concept(strategy, floors, quality, signature, warnings))
    # Best quality first; a concept is kept only if its room topology differs meaningfully from every kept one.
    for concept in sorted(valid, key=lambda c: (-round(c.quality.total, 6), STRATEGIES.index(c.strategy))):
        if any(topology_distance(concept.signature, c.signature) < MIN_TOPOLOGY_DISTANCE for c in kept):
            rejected[concept.strategy] = "NOT_MEANINGFULLY_DISTINCT"
        elif len(kept) < 3:
            kept.append(concept)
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
    return EngineResult(kept, failure, rejected, programme.assumptions)
