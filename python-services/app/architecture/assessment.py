"""Independent assessment of contract geometry: area metrics, topology/diversity signature and quality scoring.

Everything here reads the 0.1-draft PlanGeometry document (dicts), not the planner's internal objects, so it can
also assess historical candidates produced by the legacy engine.

Area conventions (geometric measurements, not jurisdiction-specific statutory definitions):
  * envelope        = union of all space polygons on a floor (wall centrelines)
  * gross floor area = envelope grown by half the EXTERIOR wall thickness (to the outer wall face)
  * footprint       = ground-floor gross floor area outline
  * clear area      = a space polygon shrunk by half the thickness of each of its walls
  * net room area   = clear area of named rooms (not circulation, not stairs)
  * circulation     = clear area of hallway spaces
  * wall area       = gross floor area minus all clear areas (no double counting of shared walls)
"""
from collections import Counter
from dataclasses import dataclass, field

CIRCULATION_TYPES = frozenset({"hallway", "foyer", "circulation"})
NON_ROOM_TYPES = CIRCULATION_TYPES | {"staircase"}
HABITABLE = frozenset({"livingRoom", "diningRoom", "kitchen", "bedroom", "study"})
WET = frozenset({"bathroom", "kitchen", "utility"})
SHARED_WALL_MIN_M = 0.6

QUALITY_WEIGHTS = {  # transparent, configurable; hard gates are separate and cannot be bought back by a high score
    "netToGross": 0.25, "naturalLight": 0.2, "furnitureFit": 0.15, "privacy": 0.15,
    "wetClustering": 0.1, "compactness": 0.15,
}


def _poly(points):
    from shapely.geometry import Polygon
    return Polygon([(p["x"], p["y"]) for p in points])


@dataclass
class FloorMetrics:
    level: int
    grossM2: float
    netRoomM2: float
    circulationM2: float
    stairM2: float
    wallM2: float
    unassignedM2: float
    roomCount: int
    openVoidM2: float = 0.0  # courtyards: holes of the footprint enclosed by exterior walls (not floor area)


@dataclass
class PlanMetrics:
    footprintM2: float
    grossFloorAreaM2: float
    netRoomM2: float
    circulationM2: float
    wallM2: float
    unassignedM2: float
    floors: list[FloorMetrics] = field(default_factory=list)

    stairM2: float = 0.0

    @property
    def net_to_gross(self) -> float:
        return self.netRoomM2 / self.grossFloorAreaM2 if self.grossFloorAreaM2 > 0 else 0.0

    @property
    def programme_to_gross(self) -> float:
        """Requested spaces (rooms and the requested staircases) over gross area: the concept quality gate."""
        return (self.netRoomM2 + self.stairM2) / self.grossFloorAreaM2 if self.grossFloorAreaM2 > 0 else 0.0

    @property
    def circulation_share(self) -> float:
        return self.circulationM2 / self.grossFloorAreaM2 if self.grossFloorAreaM2 > 0 else 0.0


def floor_metrics(floor: dict) -> FloorMetrics:
    from shapely.geometry import LineString, Polygon
    from shapely.ops import unary_union

    walls = {w["id"]: w for w in floor["walls"]}
    polys = [(_poly(r["polygon"]), r) for r in floor["rooms"]]
    envelope = unary_union([p for p, _ in polys])
    exterior_walls = [w for w in floor["walls"] if LineString([(w["start"]["x"], w["start"]["y"]), (w["end"]["x"], w["end"]["y"])]).within(envelope.boundary.buffer(1e-6))]
    ext_t = max((w["thickness"] for w in exterior_walls), default=0.0)
    gross = envelope.buffer(ext_t / 2, join_style="mitre").area
    net = circ = stair = 0.0
    clear_total = 0.0
    for poly, room in polys:
        clear = poly
        for wid in room["wallIds"]:
            wall = walls.get(wid)
            if not wall:
                continue
            seg = LineString([(wall["start"]["x"], wall["start"]["y"]), (wall["end"]["x"], wall["end"]["y"])])
            clear = clear.difference(seg.buffer(wall["thickness"] / 2, cap_style="flat"))
        area = clear.area
        clear_total += area
        if room["type"] in CIRCULATION_TYPES:
            circ += area
        elif room["type"] == "staircase":
            stair += area
        else:
            net += area
    # Space enclosed by the wall network that no room polygon covers (the legacy engine's residual "circulation").
    from shapely.ops import polygonize

    lines = unary_union([LineString([(w["start"]["x"], w["start"]["y"]), (w["end"]["x"], w["end"]["y"])]) for w in floor["walls"]])
    faces = list(polygonize(lines)) if floor["walls"] else [envelope]
    holes = [Polygon(h) for part in getattr(envelope, "geoms", [envelope]) for h in part.interiors]
    open_void = [f for f in faces if any(f.symmetric_difference(h).area < 1e-6 for h in holes)]
    enclosed = unary_union([f for f in faces if f not in open_void]) if faces else envelope
    unassigned = max(0.0, enclosed.area - enclosed.intersection(envelope).area)
    return FloorMetrics(
        level=floor["level"], grossM2=gross, netRoomM2=net, circulationM2=circ, stairM2=stair,
        wallM2=max(0.0, gross - clear_total), unassignedM2=unassigned,
        roomCount=sum(1 for _, r in polys if r["type"] not in NON_ROOM_TYPES),
        openVoidM2=sum(f.area for f in open_void),
    )


def plan_metrics(geometry: dict) -> PlanMetrics:
    floors = [floor_metrics(f) for f in geometry["floors"]]
    ground = next((f for f in floors if f.level == 0), floors[0])
    return PlanMetrics(
        footprintM2=ground.grossM2,
        grossFloorAreaM2=sum(f.grossM2 for f in floors),
        netRoomM2=sum(f.netRoomM2 for f in floors),
        circulationM2=sum(f.circulationM2 for f in floors),
        wallM2=sum(f.wallM2 for f in floors),
        unassignedM2=sum(f.unassignedM2 for f in floors),
        floors=floors,
        stairM2=sum(f.stairM2 for f in floors),
    )


def legacy_envelope_metrics(floor: dict) -> tuple[float, float]:
    """(bounding envelope area, named room area) for a legacy floor: the diagnostic behind the 84% residual defect."""
    from shapely.ops import unary_union

    rooms = unary_union([_poly(r["polygon"]) for r in floor["rooms"]])
    return rooms.envelope.area, rooms.area


# ---------------------------------------------------------------- topology / diversity
def adjacency_signature(geometry: dict) -> tuple:
    """Translation-, mirror-, rotation- and same-type-relabel-invariant description of a layout.

    Per floor: the multiset of (typeA, typeB) pairs of spaces that share a wall of at least SHARED_WALL_MIN_M,
    plus the multiset of room types touching the exterior. UUIDs, seeds and absolute positions do not appear.
    """
    from shapely.ops import unary_union

    floors = []
    for floor in sorted(geometry["floors"], key=lambda f: f["level"]):
        polys = [(_poly(r["polygon"]), r["type"]) for r in floor["rooms"]]
        edges = Counter()
        for i in range(len(polys)):
            for j in range(i + 1, len(polys)):
                shared = polys[i][0].boundary.intersection(polys[j][0].boundary).length
                if shared >= SHARED_WALL_MIN_M:
                    edges[tuple(sorted((polys[i][1], polys[j][1])))] += 1
        outline = unary_union([p for p, _ in polys]).envelope.boundary
        exposed = Counter(t for p, t in polys if p.boundary.intersection(outline).length >= SHARED_WALL_MIN_M)
        floors.append((floor["level"], tuple(sorted(edges.items())), tuple(sorted(exposed.items()))))
    return tuple(floors)


def topology_distance(a: tuple, b: tuple) -> int:
    """Number of differing adjacency relations (symmetric multiset difference) across floors."""
    total = 0
    for fa, fb in zip(a, b):
        ea, eb = Counter(dict(fa[1])), Counter(dict(fb[1]))
        total += sum(((ea - eb) + (eb - ea)).values())
    return total + abs(len(a) - len(b)) * 10


MIN_TOPOLOGY_DISTANCE = 2


def meaningfully_distinct(a: dict, b: dict) -> bool:
    return topology_distance(adjacency_signature(a), adjacency_signature(b)) >= MIN_TOPOLOGY_DISTANCE


# ---------------------------------------------------------------- circulation
MIN_CORRIDOR_CLEAR_M = 0.9   # concept-design preference, not a statutory width
MIN_DOOR_M = 0.7


def circulation_problems(geometry: dict) -> tuple[list[str], list[str]]:
    """Door-graph checks on the actual openings (not on residual space).

    Returns (blocking, warnings): every space reachable from an exterior door (upper floors through the
    staircase), no bathroom on the only route to another space, bedrooms flagged when they are a pass-through,
    hallway clear width and door widths.
    """
    blocking: list[str] = []
    warnings: list[str] = []
    graph: dict[str, set[str]] = {}
    kinds: dict[str, str] = {}
    stairs_by_level: dict[int, list[str]] = {}
    for floor in geometry["floors"]:
        walls = {w["id"]: w for w in floor["walls"]}
        by_wall: dict[str, list[str]] = {}
        for room in floor["rooms"]:
            graph.setdefault(room["id"], set())
            kinds[room["id"]] = room["type"]
            for wid in room["wallIds"]:
                by_wall.setdefault(wid, []).append(room["id"])
            if room["type"] == "staircase":
                stairs_by_level.setdefault(floor["level"], []).append(room["id"])
            if room["type"] in CIRCULATION_TYPES:
                poly = _poly(room["polygon"])
                minx, miny, maxx, maxy = poly.bounds
                thickest = max((walls[w]["thickness"] for w in room["wallIds"] if w in walls), default=0.0)
                rectangular = abs(poly.area - (maxx - minx) * (maxy - miny)) < 1e-6
                if rectangular and min(maxx - minx, maxy - miny) - thickest < MIN_CORRIDOR_CLEAR_M - 1e-9:
                    blocking.append("CORRIDOR_TOO_NARROW")
                elif not rectangular and poly.buffer(-(thickest + MIN_CORRIDOR_CLEAR_M) / 2 + 1e-6, join_style="mitre").is_empty:
                    blocking.append("CORRIDOR_TOO_NARROW")
        for opening in floor["openings"]:
            if opening["type"] != "door":
                continue
            if opening["width"] < MIN_DOOR_M - 1e-9:
                warnings.append("DOOR_NARROWER_THAN_CONCEPT_MINIMUM")
            sides = by_wall.get(opening["wallId"], [])
            if len(sides) == 2:
                graph[sides[0]].add(sides[1])
                graph[sides[1]].add(sides[0])
            elif len(sides) == 1 and floor["level"] == 0:
                graph.setdefault("outside", set()).add(sides[0])
                graph[sides[0]].add("outside")
    levels = sorted(stairs_by_level)
    for lower, upper in zip(levels, levels[1:]):
        for a in stairs_by_level[lower]:
            for b in stairs_by_level[upper]:
                graph[a].add(b)
                graph[b].add(a)

    def reach(skip: str | None = None) -> set[str]:
        seen, stack = {"outside"}, ["outside"]
        while stack:
            node = stack.pop()
            for nxt in graph.get(node, ()):
                if nxt not in seen and nxt != skip:
                    seen.add(nxt)
                    stack.append(nxt)
        return seen

    rooms = set(kinds)
    if "outside" not in graph:
        return sorted(set(blocking + ["NO_ENTRANCE"])), sorted(set(warnings))
    if not rooms <= reach():
        blocking.append("CIRCULATION_ROOM_UNREACHABLE")
    else:
        for room, kind in kinds.items():
            if kind not in ("bathroom", "bedroom"):
                continue
            cut_off = rooms - reach(skip=room) - {room}
            if kind == "bedroom" and cut_off and all(kinds[r] == "bathroom" for r in cut_off):
                continue  # an en-suite bathroom behind its bedroom is a dead end, not a pass-through
            if cut_off:
                (blocking if kind == "bathroom" else warnings).append(
                    "BATHROOM_PASS_THROUGH" if kind == "bathroom" else "BEDROOM_PASS_THROUGH")
    return sorted(set(blocking)), sorted(set(warnings))


# ---------------------------------------------------------------- quality
@dataclass
class QualityReport:
    blocking: list[str]
    warnings: list[str]
    scores: dict[str, float]
    total: float
    explanation: list[str]


def assess_quality(geometry: dict, *, furniture_missing: int = 0, furniture_required: int = 0,
                   gate_net_to_gross: float = 0.62, gate_circulation: float = 0.25) -> QualityReport:
    from shapely.ops import unary_union

    metrics = plan_metrics(geometry)
    blocking: list[str] = []
    warnings: list[str] = []
    if metrics.unassignedM2 > 0.5:
        blocking.append("UNASSIGNED_ENCLOSED_SPACE")
    if metrics.programme_to_gross < gate_net_to_gross:
        blocking.append("NET_TO_GROSS_BELOW_CONCEPT_GATE")
    if metrics.circulation_share > gate_circulation:
        blocking.append("CIRCULATION_SHARE_ABOVE_CONCEPT_GATE")
    circ_blocking, circ_warnings = circulation_problems(geometry)
    blocking += circ_blocking
    warnings += circ_warnings

    habitable = lit = 0
    bedrooms_next_to_living = bedrooms = 0
    wet_rooms = wet_clustered = 0
    aspect_penalty = 0.0
    for floor in geometry["floors"]:
        walls = {w["id"]: w for w in floor["walls"]}
        windows_by_wall = Counter(o["wallId"] for o in floor["openings"] if o["type"] == "window")
        polys = {r["id"]: (_poly(r["polygon"]), r) for r in floor["rooms"]}
        outline = unary_union([p for p, _ in polys.values()]).boundary
        for rid, (poly, room) in polys.items():
            t = room["type"]
            if t in HABITABLE:
                habitable += 1
                if any(windows_by_wall[w] for w in room["wallIds"]):
                    lit += 1
            minx, miny, maxx, maxy = poly.bounds
            short, long_ = sorted((maxx - minx, maxy - miny))
            if t not in NON_ROOM_TYPES and short > 0 and long_ / short > 2.5:
                aspect_penalty += 1
            neighbours = [o for oid, (op, o) in polys.items() if oid != rid
                          and poly.boundary.intersection(op.boundary).length >= SHARED_WALL_MIN_M]
            if t == "bedroom":
                bedrooms += 1
                if any(n["type"] == "livingRoom" for n in neighbours):
                    bedrooms_next_to_living += 1
            if t in WET:
                wet_rooms += 1
                if any(n["type"] in WET for n in neighbours):
                    wet_clustered += 1
        del outline, walls
    if habitable and lit < habitable:
        warnings.append("ROOM_WITHOUT_EXTERNAL_WINDOW")
    if aspect_penalty:
        warnings.append("ROOM_PROPORTION_ELONGATED")
    if furniture_missing:
        warnings.append("FURNITURE_LAYOUT_INCOMPLETE")
    scores = {
        "netToGross": min(1.0, metrics.net_to_gross / 0.75),
        "naturalLight": lit / habitable if habitable else 1.0,
        "furnitureFit": 1.0 - (furniture_missing / furniture_required if furniture_required else 0.0),
        "privacy": 1.0 - (bedrooms_next_to_living / bedrooms if bedrooms else 0.0),
        "wetClustering": wet_clustered / wet_rooms if wet_rooms else 1.0,
        "compactness": max(0.0, 1.0 - aspect_penalty * 0.2),
    }
    total = sum(QUALITY_WEIGHTS[k] * v for k, v in scores.items())
    explanation = [
        f"Usable room area is {metrics.net_to_gross:.0%} of the gross floor area.",
        f"{lit} of {habitable} habitable rooms have an exterior window.",
        f"Circulation takes {metrics.circulation_share:.0%} of the gross floor area.",
    ]
    if bedrooms:
        explanation.append(f"{bedrooms - bedrooms_next_to_living} of {bedrooms} bedrooms do not share a wall with the living room.")
    return QualityReport(blocking, warnings, scores, total, explanation)
