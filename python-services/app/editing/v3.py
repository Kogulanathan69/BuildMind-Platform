"""Authoritative V3 plan editing (Work Package 09).

A client never writes geometry. It sends structured, bounded operations against an exact base revision
(``baseIntegrityHash``). This module applies them to a copy, re-derives the complete bm-geometry revision (areas,
stairs, voids, furniture, type marks, hash) with ``revision + 1`` and ``parentIntegrityHash`` = the base hash, and
validates the result. Only an ACCEPTED result carries the new geometry; a rejected edit returns the reasons and the
base revision is untouched (the function is pure). Persistence as an immutable revision, optimistic concurrency on
the stored revision number and authorisation are the .NET API's job.

Operations (all orthogonal, metres):
  MOVE_WALL {level, wallId, deltaM}            move the whole collinear wall run perpendicular to itself
  RESIZE_ROOM {level, spaceId, side, deltaM}   move one side (N/S/E/W) of a room (positive = larger)
  SET_ROOM_DIMENSION {level, spaceId, axis, valueM, anchor}   axis X|Y, anchor MIN|MAX side stays fixed
  MOVE_OPENING {level, openingId, offsetM}     door/window along its wall
  RESIZE_OPENING {level, openingId, widthM}
  SWAP_ROOMS {level, spaceIdA, spaceIdB}        exchange the uses (type, name) of two rooms
  RENAME_ROOM {level, spaceId, name}
  MOVE_FURNITURE {level, index, dxM, dyM} / ROTATE_FURNITURE {level, index}
  SET_STAIR_TYPE {stairId, type}               STRAIGHT | U_SHAPED | L_SHAPED (if it fits)
"""
from __future__ import annotations

import copy
from typing import Annotated, Literal, Union

from pydantic import Field

from app.geometry.footprint.contracts import ContractModel

EPS = 1e-6
Metres = Annotated[float, Field(ge=-30, le=30, allow_inf_nan=False)]
Ref = Annotated[str, Field(min_length=1, max_length=80)]
MAX_OPERATIONS = 20
EDIT_VERSION = "bm-edit/3"


class MoveWall(ContractModel):
    op: Literal["MOVE_WALL"]
    level: int = Field(ge=0, le=2)
    wallId: Ref
    deltaM: Metres


class ResizeRoom(ContractModel):
    op: Literal["RESIZE_ROOM"]
    level: int = Field(ge=0, le=2)
    spaceId: Ref
    side: Literal["N", "S", "E", "W"]
    deltaM: Metres


class SetRoomDimension(ContractModel):
    op: Literal["SET_ROOM_DIMENSION"]
    level: int = Field(ge=0, le=2)
    spaceId: Ref
    axis: Literal["X", "Y"]
    valueM: Annotated[float, Field(gt=0.5, le=30)]
    anchor: Literal["MIN", "MAX"] = "MIN"


class MoveOpening(ContractModel):
    op: Literal["MOVE_OPENING"]
    level: int = Field(ge=0, le=2)
    openingId: Ref
    offsetM: Annotated[float, Field(ge=0, le=60)]


class ResizeOpening(ContractModel):
    op: Literal["RESIZE_OPENING"]
    level: int = Field(ge=0, le=2)
    openingId: Ref
    widthM: Annotated[float, Field(ge=0.4, le=6)]


class SwapRooms(ContractModel):
    op: Literal["SWAP_ROOMS"]
    level: int = Field(ge=0, le=2)
    spaceIdA: Ref
    spaceIdB: Ref


class RenameRoom(ContractModel):
    op: Literal["RENAME_ROOM"]
    level: int = Field(ge=0, le=2)
    spaceId: Ref
    name: Annotated[str, Field(min_length=1, max_length=60)]


class MoveFurniture(ContractModel):
    op: Literal["MOVE_FURNITURE"]
    level: int = Field(ge=0, le=2)
    index: int = Field(ge=0, le=500)
    dxM: Metres
    dyM: Metres


class RotateFurniture(ContractModel):
    op: Literal["ROTATE_FURNITURE"]
    level: int = Field(ge=0, le=2)
    index: int = Field(ge=0, le=500)


class SetStairType(ContractModel):
    op: Literal["SET_STAIR_TYPE"]
    stairId: Ref
    type: Literal["STRAIGHT", "U_SHAPED", "L_SHAPED"]


Operation = Annotated[Union[MoveWall, ResizeRoom, SetRoomDimension, MoveOpening, ResizeOpening, SwapRooms, RenameRoom,
                            MoveFurniture, RotateFurniture, SetStairType], Field(discriminator="op")]


class EditRequestV3(ContractModel):
    schemaVersion: Literal["captain-plan-edit/3"]
    geometry: dict
    baseIntegrityHash: Annotated[str, Field(pattern=r"^sha256:[0-9a-f]{64}$")]
    operations: list[Operation] = Field(min_length=1, max_length=MAX_OPERATIONS)
    requirements: dict | None = None  # bm-requirements/3.0, with slotOfSpace for requirement re-evaluation
    slotOfSpace: dict[str, str] = Field(default_factory=dict)
    regulation: dict | None = None  # {"land": MetricLand, "regulation": RegulationContextV3, "parkingSpaces": int|None}


class EditError(Exception):
    pass


# ------------------------------------------------------------------------------------------------ V3 <-> 0.1 floors
def to_v01(doc: dict) -> dict:
    floors = []
    for f in doc["floors"]:
        floors.append({
            "id": f"floor-{f['level']}", "level": f["level"],
            "rooms": [{"id": s["id"], "slotId": s.get("slotId"), "name": s["name"], "type": s["type"],
                       "polygon": [dict(p) for p in s["polygon"]], "wallIds": list(s["wallIds"])} for s in f["spaces"]],
            "walls": [{"id": w["id"], "start": dict(w["start"]), "end": dict(w["end"]), "thickness": w["thicknessM"]} for w in f["walls"]],
            "openings": [{"id": o["id"], "type": o["kind"], "wallId": o["wallId"], "offset": o["offsetM"], "width": o["widthM"]}
                         for o in f["openings"]],
        })
    return {"schemaVersion": doc["provenance"]["sourceSchemaVersion"], "projectId": doc["projectId"], "planId": doc["planId"],
            "landRevisionId": doc["landRevisionId"], "requirementsRevisionId": doc["requirementsRevisionId"],
            "coordinateSystem": doc["coordinateSystem"], "floors": floors}


def rederive(doc: dict, geometry01: dict, furniture: list[dict] | None, stair_prefs: dict[str, str]) -> dict:
    import json

    from app.geometry.contract_v3 import Envelope, Site, SiteElement, upgrade_v01

    design = {}
    lv0 = min(doc["levels"], key=lambda l: l["level"])
    if lv0["source"] == "DESIGN_INPUT":
        design = {"floorToFloorM": lv0["floorToFloorM"], "plinthM": lv0["finishedFloorLevelM"]}
    if doc["roof"]["source"] == "DESIGN_INPUT":
        design["parapetM"] = doc["roof"]["parapetM"]
    seen_courts: set[tuple] = set()   # one ring per courtyard: the same void is declared on every level
    courts = []
    for v in doc.get("voids", []):
        ring = tuple((p["x"], p["y"]) for p in v["polygon"])
        if v["kind"] == "COURTYARD" and ring not in seen_courts:
            seen_courts.add(ring)
            courts.append([(x, y) for x, y in ring])
    new = upgrade_v01(
        geometry01, revision=doc["revision"] + 1, parent_integrity_hash=doc["integrityHash"],
        source_geometry_hash=None, algorithm_version=doc["provenance"]["algorithmVersion"],
        site=Site(**doc["site"]) if doc.get("site") else None,
        envelope=Envelope(**doc["envelope"]) if doc.get("envelope") else None, design=design,
        site_elements=[SiteElement(**e) for e in doc.get("siteElements", [])], courtyards=courts,
        footprint=doc.get("footprint", "UNKNOWN"), furniture_set="v3", furniture_override=furniture,
        stair_preferences=stair_prefs,
    )
    return json.loads(new.model_dump_json())


# ------------------------------------------------------------------------------------------------ operations
def _floor(g01: dict, level: int) -> dict:
    for f in g01["floors"]:
        if f["level"] == level:
            return f
    raise EditError("LEVEL_NOT_FOUND")


def _horizontal(w) -> bool:
    return abs(w["start"]["y"] - w["end"]["y"]) < EPS


def _run(floor: dict, wall: dict) -> tuple[list[dict], float, float, float]:
    """All walls collinear and contiguous with `wall`: (walls, line coordinate, span lo, span hi)."""
    h = _horizontal(wall)
    c = wall["start"]["y"] if h else wall["start"]["x"]
    same = [w for w in floor["walls"] if _horizontal(w) == h and abs((w["start"]["y"] if h else w["start"]["x"]) - c) < EPS]

    def span(w):
        a, b = (w["start"]["x"], w["end"]["x"]) if h else (w["start"]["y"], w["end"]["y"])
        return min(a, b), max(a, b)

    lo, hi = span(wall)
    run = [wall]
    grown = True
    while grown:
        grown = False
        for w in same:
            if w in run:
                continue
            a, b = span(w)
            if a <= hi + EPS and b >= lo - EPS:
                run.append(w)
                lo, hi = min(lo, a), max(hi, b)
                grown = True
    return run, c, lo, hi


def move_wall(floor: dict, wall_id: str, delta: float) -> None:
    wall = next((w for w in floor["walls"] if w["id"] == wall_id), None)
    if wall is None:
        raise EditError("WALL_NOT_FOUND")
    if abs(delta) < EPS:
        return
    h = _horizontal(wall)
    run, c, lo, hi = _run(floor, wall)
    axis, other = ("y", "x") if h else ("x", "y")
    new_c = round(c + delta, 6)
    for r in floor["rooms"]:
        for p in r["polygon"]:
            if abs(p[axis] - c) < EPS and lo - EPS <= p[other] <= hi + EPS:
                p[axis] = new_c
    run_ids = {w["id"] for w in run}
    for w in floor["walls"]:
        for end in ("start", "end"):
            p = w[end]
            if abs(p[axis] - c) < EPS and lo - EPS <= p[other] <= hi + EPS and (w["id"] in run_ids or _horizontal(w) != h):
                if end == "start" and w["id"] not in run_ids:
                    # openings are measured from the start: keep their absolute position on the wall
                    direction = 1.0 if w["end"][axis] > p[axis] else -1.0
                    for o in floor["openings"]:
                        if o["wallId"] == w["id"]:
                            o["offset"] = round(o["offset"] - (new_c - c) * direction, 6)
                p[axis] = new_c


def _space(floor, space_id):
    s = next((r for r in floor["rooms"] if r["id"] == space_id), None)
    if s is None:
        raise EditError("SPACE_NOT_FOUND")
    return s


def _side_wall(floor, space, side) -> dict:
    xs = [p["x"] for p in space["polygon"]]
    ys = [p["y"] for p in space["polygon"]]
    target = {"N": ("y", max(ys)), "S": ("y", min(ys)), "E": ("x", max(xs)), "W": ("x", min(xs))}[side]
    for wid in space["wallIds"]:
        w = next(w for w in floor["walls"] if w["id"] == wid)
        h = _horizontal(w)
        if (target[0] == "y") == h and abs((w["start"]["y"] if h else w["start"]["x"]) - target[1]) < EPS:
            return w
    raise EditError("ROOM_SIDE_HAS_NO_WALL")


def apply(g01: dict, furniture: list[dict], stair_prefs: dict[str, str], op) -> str:
    """Mutate the 0.1 copy (and furniture override / stair preferences); return a human-readable change."""
    if op.op == "MOVE_WALL":
        move_wall(_floor(g01, op.level), op.wallId, op.deltaM)
        return f"Moved wall {op.wallId[-6:]} by {op.deltaM * 1000:.0f} mm"
    if op.op in ("RESIZE_ROOM", "SET_ROOM_DIMENSION"):
        floor = _floor(g01, op.level)
        space = _space(floor, op.spaceId)
        if op.op == "RESIZE_ROOM":
            side, delta = op.side, op.deltaM
        else:
            xs = [p["x"] for p in space["polygon"]]
            ys = [p["y"] for p in space["polygon"]]
            current = (max(xs) - min(xs)) if op.axis == "X" else (max(ys) - min(ys))
            side = ({"X": "E", "Y": "N"} if op.anchor == "MIN" else {"X": "W", "Y": "S"})[op.axis]
            delta = op.valueM - current
        sign = 1 if side in ("N", "E") else -1
        move_wall(floor, _side_wall(floor, space, side)["id"], sign * delta)
        return f"Resized {space['name']} on its {side} side by {delta * 1000:+.0f} mm"
    if op.op in ("MOVE_OPENING", "RESIZE_OPENING"):
        floor = _floor(g01, op.level)
        o = next((o for o in floor["openings"] if o["id"] == op.openingId), None)
        if o is None:
            raise EditError("OPENING_NOT_FOUND")
        if op.op == "MOVE_OPENING":
            o["offset"] = round(op.offsetM, 6)
            return f"Moved {o['type']} to {op.offsetM * 1000:.0f} mm along its wall"
        centre = o["offset"] + o["width"] / 2
        o["width"] = round(op.widthM, 6)
        o["offset"] = round(centre - op.widthM / 2, 6)
        return f"Resized {o['type']} to {op.widthM * 1000:.0f} mm"
    if op.op == "SWAP_ROOMS":
        floor = _floor(g01, op.level)
        a, b = _space(floor, op.spaceIdA), _space(floor, op.spaceIdB)
        if "hallway" in (a["type"], b["type"]) or "staircase" in (a["type"], b["type"]):
            raise EditError("CIRCULATION_CANNOT_BE_SWAPPED")
        a["type"], b["type"] = b["type"], a["type"]
        a["name"], b["name"] = b["name"], a["name"]
        a["slotId"], b["slotId"] = b.get("slotId"), a.get("slotId")
        furniture[:] = [f for f in furniture if f["spaceId"] not in (a["id"], b["id"])]
        return f"Exchanged {b['name']} and {a['name']}"
    if op.op == "RENAME_ROOM":
        _space(_floor(g01, op.level), op.spaceId)["name"] = op.name
        return f"Renamed a room to {op.name}"
    if op.op in ("MOVE_FURNITURE", "ROTATE_FURNITURE"):
        items = [f for f in furniture if f.get("_level") == op.level]
        if op.index >= len(items):
            raise EditError("FURNITURE_NOT_FOUND")
        it = items[op.index]
        if op.op == "MOVE_FURNITURE":
            for k in ("x0", "x1"):
                it[k] = round(it[k] + op.dxM, 6)
            for k in ("y0", "y1"):
                it[k] = round(it[k] + op.dyM, 6)
            return f"Moved {it['item']}"
        cx, cy = (it["x0"] + it["x1"]) / 2, (it["y0"] + it["y1"]) / 2
        w, d = it["x1"] - it["x0"], it["y1"] - it["y0"]
        it.update(x0=round(cx - d / 2, 6), x1=round(cx + d / 2, 6), y0=round(cy - w / 2, 6), y1=round(cy + w / 2, 6))
        return f"Rotated {it['item']}"
    if op.op == "SET_STAIR_TYPE":
        stair_prefs[op.stairId] = op.type
        return f"Requested a {op.type.replace('_', '-').lower()} staircase"
    raise EditError("UNSUPPORTED_OPERATION")


# ------------------------------------------------------------------------------------------------ validation
def validate(doc: dict, g01: dict, furniture_moved: bool, req=None, slot_of_space=None, regulation=None,
             slots=None) -> tuple[list[dict], list[dict]]:
    """(rejections, warnings) for a re-derived revision.

    With ``slots`` (the room programme) the requirement-slot mapping is re-checked after the edit, so a room
    cannot silently lose its identity, be duplicated, change type or fall below its requested minimum size.
    """
    from shapely.geometry import LineString, Polygon
    from shapely.ops import unary_union

    from app.architecture.assessment import circulation_problems
    from app.drawings.views import floor_outline, outer_face
    from app.geometry.furniture_v3 import validate_furniture

    rej: list[dict] = []
    warn: list[dict] = []

    def r(code, detail="", ref=None):
        rej.append({"code": code, "detail": detail, "ref": ref})

    def w(code, detail="", ref=None):
        warn.append({"code": code, "detail": detail, "ref": ref})

    for f in doc["floors"]:
        polys = {s["id"]: Polygon([(p["x"], p["y"]) for p in s["polygon"]]) for s in f["spaces"]}
        for sid, p in polys.items():
            if not p.is_valid or p.area < 0.5:
                r("ROOM_COLLAPSED", "A room became invalid or too small.", sid)
        ids = list(polys)
        for i, a in enumerate(ids):
            for b in ids[i + 1:]:
                if polys[a].is_valid and polys[b].is_valid and polys[a].intersection(polys[b]).area > 1e-4:
                    r("ROOM_OVERLAP", "Two spaces overlap.", f"{a},{b}")
        walls = {x["id"]: x for x in f["walls"]}
        for x in f["walls"]:
            if LineString([(x["start"]["x"], x["start"]["y"]), (x["end"]["x"], x["end"]["y"])]).length < 0.05:
                r("WALL_DEGENERATE", "A wall became shorter than 50 mm.", x["id"])
        for s in f["spaces"]:  # every room edge carried by walls
            ring = [(p["x"], p["y"]) for p in s["polygon"]]
            for a, b in zip(ring, ring[1:]):
                edge = LineString([a, b])
                if edge.length < EPS:
                    continue
                carried = sum(edge.intersection(LineString([(walls[x]["start"]["x"], walls[x]["start"]["y"]),
                                                            (walls[x]["end"]["x"], walls[x]["end"]["y"])])).length
                              for x in s["wallIds"] if x in walls)
                if carried < edge.length - 1e-3:
                    r("WALL_INCONSISTENT", "A room edge is not carried by its walls.", s["id"])
                    break
        by_wall: dict[str, list] = {}
        for o in f["openings"]:
            x = walls.get(o["wallId"])
            length = LineString([(x["start"]["x"], x["start"]["y"]), (x["end"]["x"], x["end"]["y"])]).length if x else 0
            if x is None or o["offsetM"] < -EPS or o["offsetM"] + o["widthM"] > length + EPS:
                r("OPENING_OUTSIDE_WALL", "An opening no longer fits its wall.", o["id"])
            elif o["offsetM"] < 0.1 - EPS or o["offsetM"] + o["widthM"] > length - 0.1 + EPS:
                w("OPENING_NEAR_WALL_END", "Less than 100 mm of wall beside an opening.", o["id"])
            by_wall.setdefault(o["wallId"], []).append(o)
        for os_ in by_wall.values():
            os_ = sorted(os_, key=lambda o: o["offsetM"])
            for a, b in zip(os_, os_[1:]):
                if a["offsetM"] + a["widthM"] + 0.1 > b["offsetM"] + EPS:
                    r("OPENINGS_OVERLAP", "Openings on one wall overlap.", f"{a['id']},{b['id']}")
    blocking, cw = circulation_problems(g01)
    for code in blocking:
        r(code, "Circulation check failed.")
    for code in cw:
        w(code)
    ground = next(f for f in doc["floors"] if f["level"] == 0)
    face = outer_face(ground)
    if doc.get("site"):
        parcel = Polygon([(p["x"], p["y"]) for p in doc["site"]["parcel"]])
        if not parcel.buffer(1e-3).contains(face):  # 1 mm: the precision of generated coordinates
            r("OUTSIDE_PARCEL", "The building leaves the parcel.")
    if doc.get("envelope") and doc["envelope"]["parts"]:
        env = unary_union([Polygon([(p["x"], p["y"]) for p in part]) for part in doc["envelope"]["parts"]])
        if not env.buffer(1e-3).contains(face):
            r("OUTSIDE_BUILDABLE_ENVELOPE", "The building leaves the buildable envelope.")
        for el in doc.get("siteElements", []):
            if Polygon([(p["x"], p["y"]) for p in el["polygon"]]).intersection(face).area > 1e-6:
                r("SITE_ELEMENT_CONFLICT", "The building now overlaps parking or the access path.")
    floors = sorted(doc["floors"], key=lambda f: f["level"])
    for lower, upper in zip(floors, floors[1:]):
        if not floor_outline(lower).buffer(0.01).contains(floor_outline(upper)):
            r("UPPER_FLOOR_UNSUPPORTED", "An upper floor extends beyond the floor below.", str(upper["level"]))
    stair_spaces = sum(1 for f in floors[:-1] for s in f["spaces"] if s["category"] == "STAIR")
    if len(doc.get("stairs", [])) < stair_spaces:
        r("STAIR_NOT_ALIGNED_OR_NOT_FITTED", "A staircase no longer aligns between floors or no longer fits.")
    fv = validate_furniture(doc)
    hard = {"FURNITURE_OUTSIDE_ROOM", "FURNITURE_OVERLAP", "DOOR_SWING_COLLISION", "FURNITURE_IN_CIRCULATION"}
    for i in fv["issues"]:
        (r if furniture_moved and i["code"] in hard else w)(i["code"], i["detail"], i["spaceId"])
    if regulation:
        from app.internal.generation_v3 import RegulationContextV3, resolve_v3
        from app.geometry.footprint.contracts import MetricLand
        from app.regulations.v3.validation import validate_geometry

        land = MetricLand.model_validate(regulation["land"])
        ctx = RegulationContextV3.model_validate(regulation["regulation"])
        types = tuple(s["type"] for f in doc["floors"] for s in f["spaces"] if s["category"] == "ROOM")
        report = validate_geometry(doc, resolve_v3(land, ctx, len(doc["levels"]), types), parking_spaces=regulation.get("parkingSpaces"))
        for c in report.checks:
            if c.outcome == "FAIL":
                r("REGULATION_CHECK_FAILED", f"{c.category}: {c.message}", getattr(c, "ruleId", None))
            elif c.outcome in ("REVIEW_REQUIRED", "INSUFFICIENT_EVIDENCE"):
                w("REGULATION_" + c.outcome, f"{c.category}")
    # The authoritative mapping is the slot id each space carries; the caller's map is only a fallback for
    # revisions produced before slot identity existed (WP09 / BL-19).
    derived = {s["id"]: s["slotId"] for f in doc["floors"] for s in f["spaces"] if s.get("slotId")}
    slot_of_space = derived or (slot_of_space or {})
    if req is not None:
        from app.architecture.requirements_v3 import RequirementsV3, evaluate, unmet_mandatory

        model = RequirementsV3.model_validate(req)
        gross = doc["areas"]["grossFloorAreaM2"]
        floors01 = [{"level": f["level"], "rooms": [{"id": s["id"], "slotId": s.get("slotId"), "type": s["type"],
                                                    "polygon": s["polygon"], "wallIds": s["wallIds"]}
                                                    for s in f["spaces"]],
                     "openings": [{"type": o["kind"], "wallId": o["wallId"], "width": o["widthM"]} for o in f["openings"]]}
                    for f in doc["floors"]]
        results = evaluate(model, floors01, footprint=doc.get("footprint", "UNKNOWN"), gross_m2=gross,
                           slot_of_room=slot_of_space or {})
        for code in unmet_mandatory(results):
            r("MANDATORY_REQUIREMENT_NOT_MET", code)
        for x in results:
            if x["status"] in ("NOT_MET", "PARTIAL") and x["priority"] == "PREFERRED":
                w("PREFERENCE_" + x["status"], x["requirement"])
    if slots is not None:
        from app.architecture.requirements_v3 import RequirementsV3
        from app.architecture.slots_v3 import validate_slots

        mapping = validate_slots(doc, slots, RequirementsV3.model_validate(req) if req is not None else None)
        for issue in mapping["issues"]:
            (r if issue["severity"] == "BLOCKING" else w)(issue["code"], issue["message"],
                                                          issue["refs"][0] if issue["refs"] else None)
    return rej, warn


def diff(before: dict, after: dict) -> dict:
    out = {"spaces": [], "openingsChanged": 0, "wallsChanged": 0,
           "grossFloorAreaM2": [before["areas"]["grossFloorAreaM2"], after["areas"]["grossFloorAreaM2"]]}
    b = {s["id"]: s for f in before["floors"] for s in f["spaces"]}
    for f in after["floors"]:
        for s in f["spaces"]:
            old = b.get(s["id"])
            if old and (abs(old["polygonAreaM2"] - s["polygonAreaM2"]) > 1e-6 or old["name"] != s["name"] or old["type"] != s["type"]):
                out["spaces"].append({"spaceId": s["id"], "name": s["name"], "beforeM2": old["polygonAreaM2"], "afterM2": s["polygonAreaM2"],
                                      "type": [old["type"], s["type"]]})
    bw = {w["id"]: w for f in before["floors"] for w in f["walls"]}
    out["wallsChanged"] = sum(1 for f in after["floors"] for w in f["walls"] if bw.get(w["id"]) and (bw[w["id"]]["start"], bw[w["id"]]["end"]) != (w["start"], w["end"]))
    bo = {o["id"]: o for f in before["floors"] for o in f["openings"]}
    out["openingsChanged"] = sum(1 for f in after["floors"] for o in f["openings"] if bo.get(o["id"]) and (bo[o["id"]]["offsetM"], bo[o["id"]]["widthM"]) != (o["offsetM"], o["widthM"]))
    return out


def edit(req: EditRequestV3) -> dict:
    from app.geometry.contract_v3 import ACCEPTED_SCHEMA_VERSIONS, verify

    base = req.geometry
    if base.get("schemaVersion") not in ACCEPTED_SCHEMA_VERSIONS or not verify(base):
        return _result("REJECTED", base, [{"code": "BASE_GEOMETRY_INVALID", "detail": "Integrity hash mismatch."}])
    if base["integrityHash"] != req.baseIntegrityHash:
        return _result("REJECTED", base, [{"code": "STALE_REVISION", "detail": "The plan changed since this edit was prepared."}])
    from app.geometry.planning_frame import level_document, plan_angle

    # A plan that stands at an angle is edited square-on; the result goes back to the land's coordinates.
    angle = plan_angle(base["floors"])
    square = level_document(base, angle) if angle else base
    g01 = copy.deepcopy(to_v01(square))
    furniture = [dict(it, _level=f["level"]) for f in square["floors"] for it in f["furniture"]]
    stair_prefs = {st["lowerSpaceId"]: st["type"] for st in square.get("stairs", [])}
    moved = False
    changes = []
    try:
        for op in req.operations:
            if op.op == "SET_STAIR_TYPE":
                st = next((s for s in base.get("stairs", []) if s["id"] == op.stairId), None)
                if st is None:
                    raise EditError("STAIR_NOT_FOUND")
                stair_prefs[st["lowerSpaceId"]] = op.type
                changes.append(f"Requested a {op.type.replace('_', '-').lower()} staircase")
                continue
            changes.append(apply(g01, furniture, stair_prefs, op))
            moved = moved or op.op in ("MOVE_FURNITURE", "ROTATE_FURNITURE")
    except EditError as error:
        return _result("REJECTED", base, [{"code": str(error), "detail": "The operation does not match this revision."}])
    geometry_ops = any(op.op in ("MOVE_WALL", "RESIZE_ROOM", "SET_ROOM_DIMENSION", "SWAP_ROOMS") for op in req.operations)
    override = None if geometry_ops and not moved else [{k: v for k, v in it.items() if k != "_level"} for it in furniture]
    try:
        new = rederive(square, g01, override, stair_prefs)
    except Exception:  # geometry that cannot even be derived is rejected, never returned
        return _result("REJECTED", base, [{"code": "GEOMETRY_NOT_DERIVABLE", "detail": "The edited plan is not a valid plan."}])
    for op in req.operations:
        if op.op == "SET_STAIR_TYPE":
            st = next(s for s in base["stairs"] if s["id"] == op.stairId)
            got = next((s for s in new["stairs"] if s["lowerSpaceId"] == st["lowerSpaceId"]), None)
            if got is None or got["type"] != op.type:
                return _result("REJECTED", base, [{"code": "STAIR_TYPE_DOES_NOT_FIT", "detail": f"A {op.type} stair does not fit this space."}])
    rejections, warnings = validate(new, to_v01(new), moved, req.requirements, req.slotOfSpace, req.regulation)
    if rejections:
        return _result("REJECTED", base, rejections, warnings, changes)
    if angle:
        new = _back_to_land(base, new, angle)
    return _result("ACCEPTED", base, [], warnings, changes, new)


def _back_to_land(base: dict, square: dict, angle: float) -> dict:
    from app.geometry.contract_v3 import integrity_hash
    from app.geometry.planning_frame import STORED_PLACES, turn_points

    new = turn_points(square, angle, STORED_PLACES)
    new |= {k: base[k] for k in ("site", "envelope", "siteElements") if k in base}
    new["parentIntegrityHash"] = base["integrityHash"]
    new["integrityHash"] = integrity_hash(new)
    return new


def _result(status, base, rejections, warnings=(), changes=(), new=None) -> dict:
    out = {"schemaVersion": "captain-plan-edit-result/3", "editVersion": EDIT_VERSION, "status": status,
           "baseIntegrityHash": base.get("integrityHash"), "baseRevision": base.get("revision"),
           "rejections": list(rejections), "warnings": list(warnings), "changes": list(changes)}
    if new is not None:
        out |= {"geometry": new, "revision": new["revision"], "integrityHash": new["integrityHash"], "diff": diff(base, new)}
    return out
