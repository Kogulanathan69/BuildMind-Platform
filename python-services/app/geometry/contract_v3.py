"""Authoritative geometry contract V3 (``bm-geometry/3.0``, Module 08).

One versioned document shared by generation, validation, drawings, schedules and exports. It is produced
from the 0.1-draft PlanGeometry (V1 legacy or V2 engine output) by :func:`upgrade_v01`, so every stored
revision can be read without a destructive migration.

Area vocabulary (all m², explicit; no field is called ``floorAreaM2``):

* ``roomPolygonAreaM2``  Σ room/space polygons measured to wall centrelines. This is what legacy
                          ``floorAreaM2`` meant for ``captain-generation-adapter`` jobs.
* ``grossFloorAreaM2``    Σ per-floor area to the outer face of exterior walls. This is what V2 engine
                          ``floorAreaM2`` meant (``bm-architectural-engine/2``).
* ``footprintGrossM2``    ground-floor gross area.
* ``netUsableM2``         clear area of rooms (wall thickness removed), excluding circulation and stairs.
* ``circulationM2``, ``stairM2``, ``wallM2``, ``unassignedM2`` as in ``app.architecture.assessment``.
* ``regulatoryCoverageAreaM2`` / ``regulatoryFarAreaM2``  the areas used for coverage and FAR
                          *calculations* (footprint gross, total gross). Which area a real regulation
                          counts is a rule-level fact, so ``regulatoryAreaDefinitionReviewed`` stays false
                          until a reviewed rule defines it.

Hashing: ``integrityHash = "sha256:" + hex(sha256(canonical_bytes(document without integrityHash)))``.
Canonical bytes are UTF-8 JSON with sorted keys, no insignificant whitespace, ``ensure_ascii=False``, and
all floats rounded to 6 decimals at construction time. The geometry hash of the *source* 0.1-draft
document is kept unchanged as ``sourceGeometryHash``, so existing exact-byte bindings stay valid.
"""

from __future__ import annotations

from app.geometry.opening_span import axis_interval

import hashlib
import json
from typing import Literal

from pydantic import BaseModel, ConfigDict, Field

from app.architecture.assessment import CIRCULATION_TYPES, plan_metrics

SCHEMA_VERSION = "bm-geometry/3.1"  # 3.1 adds footprint, voids, stairs; readers accept 3.0
ACCEPTED_SCHEMA_VERSIONS = ("bm-geometry/3.0", "bm-geometry/3.1")
ROUND = 6

DESIGN_DEFAULTS = {
    "floorToFloorM": 3.0,
    "plinthM": 0.45,
    "parapetM": 0.9,
    "doorHeightM": 2.1,
    "windowHeightM": 1.2,
    "windowSillM": 0.9,
    "highWindowHeightM": 0.6,
    "highWindowSillM": 1.5,
}
WET_TYPES = frozenset({"bathroom", "utility"})
Source = Literal["DESIGN_INPUT", "DESIGN_DEFAULT", "GEOMETRY"]


class _M(BaseModel):
    model_config = ConfigDict(extra="forbid", frozen=True)


class Pt(_M):
    x: float
    y: float


class SiteEdge(_M):
    index: int
    role: Literal["FRONT", "REAR", "SIDE", "UNKNOWN"]
    lengthM: float


class Site(_M):
    parcel: list[Pt]
    edges: list[SiteEdge]
    northBearingDeg: float | None
    northReference: Literal["GRID", "TRUE"] | None
    boundaryProvenance: Literal["USER_ESTIMATED", "MAP_DERIVED", "SURVEY_EXTRACTED", "PROFESSIONALLY_VERIFIED"]
    landAreaM2: float


class Envelope(_M):
    parts: list[list[Pt]]
    status: Literal["FEASIBLE", "INFEASIBLE", "REVIEW_REQUIRED"]
    policyVersion: str
    ruleSetVersion: str | None
    syntheticEvidence: bool


class Level(_M):
    level: int
    name: str
    finishedFloorLevelM: float
    floorToFloorM: float
    source: Source


class Space(_M):
    id: str
    code: str
    name: str
    type: str
    category: Literal["ROOM", "CIRCULATION", "STAIR"]
    polygon: list[Pt]
    wallIds: list[str]
    polygonAreaM2: float
    # Authoritative requirement identity (WP09 / BL-19): the slot this space realises. None for circulation the
    # engine generates and for geometry produced before slot identity existed (V1/V2 and early V3 revisions).
    slotId: str | None = None


class Wall(_M):
    id: str
    start: Pt
    end: Pt
    thicknessM: float
    kind: Literal["EXTERIOR", "INTERIOR"]


class Swing(_M):
    hingeAtOffsetStart: bool
    intoSpaceId: str


class Opening(_M):
    id: str
    kind: Literal["door", "window"]
    wallId: str
    offsetM: float
    widthM: float
    heightM: float
    sillM: float
    typeMark: str
    connects: list[str]
    swing: Swing | None
    heightSource: Source


class Furniture(_M):
    spaceId: str
    item: str
    x0: float
    y0: float
    x1: float
    y1: float


class Floor(_M):
    level: int
    spaces: list[Space]
    walls: list[Wall]
    openings: list[Opening]
    furniture: list[Furniture]


class Void(_M):
    """Open space that is NOT floor area: a courtyard (open to the sky) or a stair opening in a floor slab."""
    id: str
    kind: Literal["COURTYARD", "STAIR_OPENING"]
    level: int
    polygon: list[Pt]
    areaM2: float


class StairFlight(_M):
    id: str
    startCentre: Pt   # centreline point at the first (bottom) riser
    endCentre: Pt     # centreline point at the last riser
    widthM: float
    risers: int
    treadLines: list[list[Pt]]  # nosing lines, bottom to top
    baseHeightM: float  # height of the flight's bottom above the lower finished floor


class StairLanding(_M):
    id: str
    polygon: list[Pt]
    heightM: float  # above the lower finished floor


class Stair(_M):
    id: str
    type: Literal["STRAIGHT", "L_SHAPED", "U_SHAPED"]
    fromLevel: int
    toLevel: int
    lowerSpaceId: str
    upperSpaceId: str
    floorToFloorM: float
    riserCount: int
    riserHeightM: float
    goingM: float
    widthM: float
    flights: list[StairFlight]
    landings: list[StairLanding]
    openingVoidId: str
    arrival: Pt
    headroomM: float | None
    source: Source
    legalStatus: Literal["REVIEW_REQUIRED"] = "REVIEW_REQUIRED"
    assumptions: list[str]


class SiteElement(_M):
    kind: Literal["PARKING_BAY", "PEDESTRIAN_PATH", "DRIVEWAY"]
    polygon: list[Pt]
    source: Source


class Roof(_M):
    form: Literal["FLAT_CONCEPT"]
    parapetM: float
    source: Source


class SectionCut(_M):
    id: Literal["A-A", "B-B"]
    axis: Literal["X", "Y"]
    atM: float


class FloorAreas(_M):
    level: int
    grossM2: float
    netUsableM2: float
    circulationM2: float
    stairM2: float
    wallM2: float
    unassignedM2: float
    roomPolygonAreaM2: float


class Areas(_M):
    landAreaM2: float | None
    footprintGrossM2: float
    grossFloorAreaM2: float
    netUsableM2: float
    roomPolygonAreaM2: float
    circulationM2: float
    stairM2: float
    wallM2: float
    unassignedM2: float
    regulatoryCoverageAreaM2: float
    regulatoryFarAreaM2: float
    coveragePercent: float | None
    floorAreaRatio: float | None
    regulatoryAreaDefinitionReviewed: bool
    perFloor: list[FloorAreas]


class Provenance(_M):
    sourceSchemaVersion: str
    sourceGeometryHash: str | None
    algorithmVersion: str | None
    legacyFloorAreaM2Meaning: Literal["ROOM_POLYGON_SUM", "GROSS_FLOOR_AREA", "UNKNOWN"]
    derived: list[str]
    designDefaultsUsed: list[str]
    warnings: list[str]


class GeometryV3(_M):
    schemaVersion: Literal["bm-geometry/3.0", "bm-geometry/3.1"] = SCHEMA_VERSION
    projectId: str
    planId: str
    landRevisionId: str
    requirementsRevisionId: str | None
    revision: int = Field(ge=1)
    parentIntegrityHash: str | None
    coordinateSystem: dict
    units: Literal["m"] = "m"
    site: Site | None
    envelope: Envelope | None
    levels: list[Level]
    floors: list[Floor]
    roof: Roof
    sectionCuts: list[SectionCut]
    siteElements: list[SiteElement] = []
    footprint: Literal["RECTANGULAR", "STEPPED", "LINEAR", "L_SHAPED", "COURTYARD", "U_SHAPED", "UNKNOWN"] = "UNKNOWN"
    voids: list[Void] = []
    stairs: list[Stair] = []
    areas: Areas
    provenance: Provenance
    integrityHash: str = ""


# ------------------------------------------------------------------------------------------------ hashing
def canonical_bytes(doc: GeometryV3 | dict) -> bytes:
    data = doc.model_dump(mode="json") if isinstance(doc, BaseModel) else dict(doc)
    data.pop("integrityHash", None)
    return json.dumps(data, sort_keys=True, separators=(",", ":"), ensure_ascii=False, allow_nan=False).encode("utf-8")


def integrity_hash(doc: GeometryV3 | dict) -> str:
    return "sha256:" + hashlib.sha256(canonical_bytes(doc)).hexdigest()


def verify(doc: GeometryV3 | dict) -> bool:
    stated = doc.integrityHash if isinstance(doc, BaseModel) else doc.get("integrityHash")
    return bool(stated) and stated == integrity_hash(doc)


# ------------------------------------------------------------------------------------------------ helpers
def _r(v: float) -> float:
    return round(float(v) + 0.0, ROUND)


def _pt(p) -> Pt:
    return Pt(x=_r(p["x"]), y=_r(p["y"]))


def _code(i: int) -> str:
    s = ""
    i += 1
    while i:
        i, rem = divmod(i - 1, 26)
        s = chr(65 + rem) + s
    return s


def _category(room_type: str) -> str:
    if room_type in CIRCULATION_TYPES:
        return "CIRCULATION"
    return "STAIR" if room_type == "staircase" else "ROOM"


def _rect_of(polygon) -> tuple[float, float, float, float] | None:
    xs = [p["x"] for p in polygon]
    ys = [p["y"] for p in polygon]
    x0, x1, y0, y1 = min(xs), max(xs), min(ys), max(ys)
    ring = polygon[:-1] if polygon[0] == polygon[-1] else polygon
    if len(ring) != 4 or any(not (abs(p["x"] - x0) < 1e-6 or abs(p["x"] - x1) < 1e-6) or
                             not (abs(p["y"] - y0) < 1e-6 or abs(p["y"] - y1) < 1e-6) for p in ring):
        return None
    return x0, y0, x1, y1


def _swing_target(wall_rooms: list[dict]) -> dict:
    if len(wall_rooms) == 1:
        return wall_rooms[0]
    non_circ = [r for r in wall_rooms if r["type"] not in CIRCULATION_TYPES]
    if len(non_circ) == 1:
        return non_circ[0]
    from shapely.geometry import Polygon

    return max(wall_rooms, key=lambda r: (Polygon([(p["x"], p["y"]) for p in r["polygon"]]).area, r["id"]))


def _approach(square, wall: dict, depth: float = 0.6):
    """The passage-deep strip of a door square that lies against its wall."""
    from app.architecture.planner import Rect

    if abs(wall["start"]["y"] - wall["end"]["y"]) < 1e-9:
        y = wall["start"]["y"]
        low, high = (y, y + depth) if square.y0 >= y - 1e-6 else (y - depth, y)
        return Rect(square.x0, low, square.x1, high)
    x = wall["start"]["x"]
    left, right = (x, x + depth) if square.x0 >= x - 1e-6 else (x - depth, x)
    return Rect(left, square.y0, right, square.y1)


def _swing_square(wall: dict, offset: float, width: float, room_rect) -> tuple[float, float, float, float]:
    (sx, sy), (ex, ey) = (wall["start"]["x"], wall["start"]["y"]), (wall["end"]["x"], wall["end"]["y"])
    lo, hi = axis_interval((sx, sy), (ex, ey), offset, width)  # offset runs from wall.start, whichever end is lower
    if abs(sy - ey) < 1e-9:  # horizontal wall
        up = room_rect[1] >= sy - 1e-6
        return (lo, sy, hi, sy + width) if up else (lo, sy - width, hi, sy)
    right = room_rect[0] >= sx - 1e-6
    return (sx, lo, sx + width, hi) if right else (sx - width, lo, sx, hi)


# ------------------------------------------------------------------------------------------------ upgrade
def upgrade_v01(geometry: dict, **options) -> GeometryV3:
    """Upgrade 0.1-draft floors to bm-geometry/3.x, working square-on when the plan stands at an angle."""
    from app.geometry.planning_frame import STORED_PLACES, level_document, plan_angle, turn_points, turn_ring

    angle = plan_angle(geometry.get("floors", []))
    if not angle:
        return _upgrade_square(geometry, **options)
    site, envelope = options.get("site"), options.get("envelope")
    elements = options.get("site_elements") or []
    levelled = dict(options)
    if site is not None:
        data = site.model_dump(mode="json")
        levelled["site"] = Site(**level_document({"site": data}, angle)["site"])
    if envelope is not None:
        levelled["envelope"] = Envelope(**turn_points(envelope.model_dump(mode="json"), -angle))
    levelled["site_elements"] = [SiteElement(**turn_points(e.model_dump(mode="json"), -angle)) for e in elements]
    levelled["courtyards"] = [turn_ring(ring, -angle) for ring in options.get("courtyards") or []]
    doc = _upgrade_square(turn_points(geometry, -angle), **levelled).model_dump(mode="json")
    turned = turn_points(doc, angle, STORED_PLACES)
    # The confirmed land, envelope and site elements are carried exactly as they were given.
    turned["site"] = site.model_dump(mode="json") if site is not None else None
    turned["envelope"] = envelope.model_dump(mode="json") if envelope is not None else None
    turned["siteElements"] = [e.model_dump(mode="json") for e in elements]
    result = GeometryV3.model_validate(turned)
    return result.model_copy(update={"integrityHash": integrity_hash(result)})


def _upgrade_square(
    geometry: dict,
    *,
    revision: int = 1,
    parent_integrity_hash: str | None = None,
    source_geometry_hash: str | None = None,
    algorithm_version: str | None = None,
    site: Site | None = None,
    envelope: Envelope | None = None,
    design: dict | None = None,
    site_elements: list[SiteElement] | None = None,
    courtyards: list | None = None,
    slot_of_room: dict[str, str] | None = None,
    footprint: str = "UNKNOWN",
    furniture_set: str = "v1",
    furniture_override: list[dict] | None = None,
    stair_preferences: dict[str, str] | None = None,
) -> GeometryV3:
    """Build the V3 document from a 0.1-draft PlanGeometry dict. Pure and deterministic."""
    from app.architecture.furniture import furnish
    from app.architecture.planner import Rect

    design = design or {}
    used_defaults: set[str] = set()
    derived = ["spaceCodes", "wallKinds", "openingTypeMarks", "openingSwings", "furniture", "levels", "sectionCuts", "areas"]
    warnings: list[str] = []

    def value(key: str) -> tuple[float, Source]:
        if design.get(key) is not None:
            return float(design[key]), "DESIGN_INPUT"
        used_defaults.add(key)
        return DESIGN_DEFAULTS[key], "DESIGN_DEFAULT"

    metrics = plan_metrics(geometry)
    by_level = {m.level: m for m in metrics.floors}
    floors_src = sorted(geometry["floors"], key=lambda f: f["level"])

    # ---- levels
    f2f, f2f_src = value("floorToFloorM")
    plinth, plinth_src = value("plinthM")
    parapet, parapet_src = value("parapetM")
    levels = [
        Level(level=f["level"], name=("Ground floor" if f["level"] == 0 else f"Level {f['level']}"),
              finishedFloorLevelM=_r(plinth + f["level"] * f2f), floorToFloorM=_r(f2f),
              source="DESIGN_INPUT" if f2f_src == plinth_src == "DESIGN_INPUT" else "DESIGN_DEFAULT")
        for f in floors_src
    ]

    # ---- exterior wall detection (single owner == exterior; matches the engine's classification)
    code_counter = 0
    out_floors: list[Floor] = []
    door_types: dict[tuple, str] = {}
    window_types: dict[tuple, str] = {}
    pending_openings: list[tuple[int, dict, dict, list[dict], float, float, str]] = []
    room_poly_total = 0.0
    floor_room_poly: dict[int, float] = {}

    from shapely.geometry import Polygon

    for floor in floors_src:
        walls = {w["id"]: w for w in floor["walls"]}
        owners: dict[str, list[dict]] = {wid: [] for wid in walls}
        spaces: list[Space] = []
        for room in sorted(floor["rooms"], key=lambda r: (min(p["y"] for p in r["polygon"]) * -1,
                                                          min(p["x"] for p in r["polygon"]), r["id"])):
            for wid in room["wallIds"]:
                owners.setdefault(wid, []).append(room)
            area = Polygon([(p["x"], p["y"]) for p in room["polygon"]]).area
            room_poly_total += area
            floor_room_poly[floor["level"]] = floor_room_poly.get(floor["level"], 0.0) + area
            spaces.append(Space(
                id=room["id"], code=_code(code_counter), name=room.get("name") or room["type"], type=room["type"],
                category=_category(room["type"]), polygon=[_pt(p) for p in room["polygon"]],
                wallIds=list(room["wallIds"]), polygonAreaM2=_r(area),
                slotId=room.get("slotId") or (slot_of_room or {}).get(room["id"]),
            ))
            code_counter += 1
        out_walls = [Wall(id=w["id"], start=_pt(w["start"]), end=_pt(w["end"]), thicknessM=_r(w["thickness"]),
                          kind="EXTERIOR" if len(owners.get(w["id"], [])) <= 1 else "INTERIOR")
                     for w in floor["walls"]]
        kinds = {w.id: w.kind for w in out_walls}

        # ---- openings (marks assigned after all floors so types are building-wide)
        for o in floor["openings"]:
            rooms = owners.get(o["wallId"], [])
            if o["type"] == "door":
                h, src = value("doorHeightM")
                sill = 0.0
                key = ("door", _r(o["width"]), _r(h), kinds.get(o["wallId"], "INTERIOR"))
                door_types.setdefault(key, "")
            else:
                wet = any(r["type"] in WET_TYPES for r in rooms)
                h, src = value("highWindowHeightM" if wet else "windowHeightM")
                sill, _ = value("highWindowSillM" if wet else "windowSillM")
                key = ("window", _r(o["width"]), _r(h), _r(sill))
                window_types.setdefault(key, "")
            pending_openings.append((floor["level"], o, key, rooms, h, sill, src))

        # ---- furniture (axis-aligned rooms only; others are reported, never guessed)
        furniture: list[Furniture] = []
        interior_half = min((w["thickness"] for w in floor["walls"]), default=0.115) / 2
        room_ids = {r["id"] for r in floor["rooms"]}
        if furniture_override is not None:
            furniture = [Furniture(**{k: (_r(v) if isinstance(v, float) else v) for k, v in it.items()})
                         for it in furniture_override if it["spaceId"] in room_ids]
        for room in ([] if furniture_override is not None else floor["rooms"]):
            rect = _rect_of(room["polygon"])
            if rect is None:
                if room["type"] not in CIRCULATION_TYPES:
                    warnings.append("FURNITURE_NOT_DERIVED_NON_RECTANGULAR")
                continue
            blocked = []
            for o in floor["openings"]:
                if o["type"] != "door" or o["wallId"] not in room["wallIds"]:
                    continue
                square = Rect(*_swing_square(walls[o["wallId"]], o["offset"], o["width"], rect))
                if _swing_target(owners.get(o["wallId"], [room]))["id"] != room["id"]:
                    if furniture_set != "v3":
                        continue
                    square = _approach(square, walls[o["wallId"]])  # the door swings away; keep the way in clear
                blocked.append(square)
            if furniture_set == "v3":
                from app.geometry.furniture_v3 import furnish_v3

                spans = []
                for o in floor["openings"]:
                    if o["type"] == "window" and o["wallId"] in room["wallIds"]:
                        w = walls[o["wallId"]]
                        (sx, sy), (ex, ey) = (w["start"]["x"], w["start"]["y"]), (w["end"]["x"], w["end"]["y"])
                        lo, hi = axis_interval((sx, sy), (ex, ey), o["offset"], o["width"])
                        if abs(sy - ey) < 1e-9:
                            spans.append((Rect(lo, sy, hi, sy), o["id"]))
                        else:
                            spans.append((Rect(sx, lo, sx, hi), o["id"]))
                # Per-side wall faces (exterior walls are thicker): furniture never enters a wall.
                from types import SimpleNamespace

                sp = SimpleNamespace(polygon=[_pt(p) for p in room["polygon"]], wallIds=room["wallIds"])
                wall_objs = {wid: SimpleNamespace(thicknessM=w["thickness"], start=_pt(w["start"]), end=_pt(w["end"]))
                             for wid, w in walls.items()}
                from app.geometry.stairs_v3 import _clear_rect

                items, _missing = furnish_v3(room["type"], Rect(*_clear_rect(sp, wall_objs)), 0.0, blocked, False, spans)
            else:
                items, _missing = furnish(room["type"], Rect(*rect), interior_half, blocked, False)
            for item in items:
                furniture.append(Furniture(spaceId=room["id"], item=item.kind, x0=_r(item.rect.x0), y0=_r(item.rect.y0),
                                           x1=_r(item.rect.x1), y1=_r(item.rect.y1)))
        out_floors.append(Floor(level=floor["level"], spaces=spaces, walls=out_walls, openings=[], furniture=furniture))

    for i, key in enumerate(sorted(door_types, key=lambda k: (k[3] != "EXTERIOR", k[1], k[2]))):
        door_types[key] = f"D{i + 1}"
    for i, key in enumerate(sorted(window_types, key=lambda k: (k[1], k[2], k[3]))):
        window_types[key] = f"W{i + 1}"

    openings_by_level: dict[int, list[Opening]] = {}
    for level, o, key, rooms, h, sill, src in pending_openings:
        swing = None
        if o["type"] == "door" and rooms:
            swing = Swing(hingeAtOffsetStart=True, intoSpaceId=_swing_target(rooms)["id"])
        openings_by_level.setdefault(level, []).append(Opening(
            id=o["id"], kind=o["type"], wallId=o["wallId"], offsetM=_r(o["offset"]), widthM=_r(o["width"]),
            heightM=_r(h), sillM=_r(sill), typeMark=(door_types if o["type"] == "door" else window_types)[key],
            connects=sorted(r["id"] for r in rooms), swing=swing, heightSource=src,
        ))
    out_floors = [f.model_copy(update={"openings": openings_by_level.get(f.level, [])}) for f in out_floors]

    # ---- section cuts through the building centre (coordinated with elevations/sections drawings)
    pts = [(p.x, p.y) for f in out_floors for s in f.spaces for p in s.polygon]
    cx = (min(x for x, _ in pts) + max(x for x, _ in pts)) / 2
    cy = (min(y for _, y in pts) + max(y for _, y in pts)) / 2
    cuts = [SectionCut(id="A-A", axis="X", atM=_r(cy)), SectionCut(id="B-B", axis="Y", atM=_r(cx))]

    # ---- areas
    land = site.landAreaM2 if site else None
    per_floor = [FloorAreas(level=m.level, grossM2=_r(m.grossM2), netUsableM2=_r(m.netRoomM2),
                            circulationM2=_r(m.circulationM2), stairM2=_r(m.stairM2), wallM2=_r(m.wallM2),
                            unassignedM2=_r(m.unassignedM2), roomPolygonAreaM2=_r(floor_room_poly.get(m.level, 0.0)))
                 for m in sorted(by_level.values(), key=lambda m: m.level)]
    areas = Areas(
        landAreaM2=_r(land) if land else None,
        footprintGrossM2=_r(metrics.footprintM2),
        grossFloorAreaM2=_r(metrics.grossFloorAreaM2),
        netUsableM2=_r(metrics.netRoomM2),
        roomPolygonAreaM2=_r(room_poly_total),
        circulationM2=_r(metrics.circulationM2),
        stairM2=_r(metrics.stairM2),
        wallM2=_r(metrics.wallM2),
        unassignedM2=_r(metrics.unassignedM2),
        regulatoryCoverageAreaM2=_r(metrics.footprintM2),
        regulatoryFarAreaM2=_r(metrics.grossFloorAreaM2),
        coveragePercent=_r(metrics.footprintM2 / land * 100) if land else None,
        floorAreaRatio=_r(metrics.grossFloorAreaM2 / land) if land else None,
        regulatoryAreaDefinitionReviewed=False,
        perFloor=per_floor,
    )
    if metrics.unassignedM2 > 0.5:
        warnings.append("UNASSIGNED_ENCLOSED_AREA")

    # ---- voids (courtyards, stair openings) and staircase geometry (WP03)
    from app.geometry.stairs_v3 import derive_stairs

    # A courtyard is open to the sky, so the same void continues through every level of the building (WP04).
    voids: list[Void] = []
    for i, ring in enumerate(courtyards or []):
        poly = Polygon(ring)
        points = [Pt(x=_r(x), y=_r(y)) for x, y in list(poly.exterior.coords)[:-1]]
        for lv in levels:
            voids.append(Void(id=f"court-{i + 1}-l{lv.level}", kind="COURTYARD", level=lv.level,
                              polygon=points, areaM2=_r(poly.area)))
    stairs, stair_voids, stair_warnings = derive_stairs(out_floors, levels, f2f, f2f_src, stair_preferences)
    voids += stair_voids
    warnings += stair_warnings
    if stairs:
        derived.append("stairs")

    algo = algorithm_version or ""
    meaning = ("GROSS_FLOOR_AREA" if algo.startswith("bm-architectural-engine")
               else "ROOM_POLYGON_SUM" if algo.startswith("captain-generation-adapter") else "UNKNOWN")

    doc = GeometryV3(
        projectId=str(geometry["projectId"]), planId=str(geometry["planId"]),
        landRevisionId=str(geometry["landRevisionId"]),
        requirementsRevisionId=str(geometry["requirementsRevisionId"]) if geometry.get("requirementsRevisionId") else None,
        revision=revision, parentIntegrityHash=parent_integrity_hash,
        coordinateSystem=geometry.get("coordinateSystem") or {},
        site=site, envelope=envelope, levels=levels, floors=out_floors,
        roof=Roof(form="FLAT_CONCEPT", parapetM=_r(parapet), source=parapet_src),
        sectionCuts=cuts, siteElements=site_elements or [], areas=areas, footprint=footprint,
        voids=voids, stairs=stairs,
        provenance=Provenance(
            sourceSchemaVersion=str(geometry.get("schemaVersion", "0.1-draft")), sourceGeometryHash=source_geometry_hash,
            algorithmVersion=algorithm_version, legacyFloorAreaM2Meaning=meaning, derived=derived,
            designDefaultsUsed=sorted(used_defaults), warnings=sorted(set(warnings)),
        ),
    )
    return doc.model_copy(update={"integrityHash": integrity_hash(doc)})
