"""Captain generation adapter: D02 feasibility -> D04 bounded search -> M6 GenerationResult (draft contract).

No new placement, feasibility or regulatory rules are introduced. This module only:
* builds the trusted D02/D03/D04 inputs from one GenerationInput;
* maps every non-success to a truthful M6 outcome with a fixed reason code (never a partial or invalid layout);
* converts the three D04 candidates (axis-aligned room rectangles) into M3 draft PlanGeometry: one floor at level 0,
  four walls per room, plus generated doors (entrance + internal access tree) and windows (app.internal.openings);
* validates the envelope with the existing GenerationResult model, so an inconsistent result can never leave the
  service.

Limitations (recorded, not hidden):
* Setback evidence is accepted ONLY as an explicit synthetic reviewed snapshot (D02/D04 design). Real reviewed
  constraints are not available (G06), so any other evidence yields NEEDS_REVIEW.
* Adjacency preferences are treated as optional preferences.
* Physical access is validated (every room reachable through doors from an external entrance); door/window sizes are
  design preferences (WARNING), not regulatory minimums. There are no corridors: rooms connect directly.
* Walls are room-boundary segments with a fixed nominal thickness. Shared-wall topology (JC-01/JC-02) is open, so
  adjacent rooms keep coincident walls.
"""
import json
from collections import Counter
from datetime import datetime, timezone
from hashlib import sha256
from typing import Literal, Union
from uuid import UUID, uuid5

from pydantic import Field, StrictBool, StrictInt

from app.geometry.footprint.area import AreaAssumptions
from app.geometry.footprint.contracts import ContractModel, Diagnostic, MetricLand, NonNilUUID
from app.geometry.footprint.feasibility import ReviewedSetbackSnapshot, _setback_rules, assess_feasibility
from app.geometry.footprint.parcel import ConfirmedMetricParcel, ParcelError, validate_confirmed_parcel
from app.geometry.footprint.setbacks import FootprintError, build_footprint
from app.geometry.layout_diversity import canonical_rooms, compare_layouts
from app.geometry.layout_validation import Status, _variants, generate_alternatives
from app.geometry.placement.contracts import PlacementAssessment, PlacementRequirements, SearchLimits, SlotPlacementPolicy
from app.geometry.placement.engine import PlacedRoom, Room, Rule, Search, _shared_wall
from app.internal.openings import generate_openings
from app.plans.generation.contracts import (
    AdjacencyPreference,
    GenerationInput,
    GenerationResult,
    RegulatoryEvidence,
    RoomDimensions,
    Seed,
)
from app.regulations import ApplicableRegulatoryConstraints, REGULATION_DIAGNOSTIC_MESSAGES, evaluate_feasibility_constraints, evaluate_plan_compliance

RESULT_SCHEMA = "m6-generation-result/0.1-draft"
ALGORITHM_VERSION = "captain-generation-adapter/1+d04"
VALIDATOR_VERSION = "captain-d04-validation/1"
DIVERSITY_VERSION = "captain-diversity/1"
GEOMETRY_SCHEMA = "0.1-draft"
NOMINAL_WALL_THICKNESS_M = 0.1
_NAMESPACE = UUID("6f1c9e52-4a8b-5d0e-9c3a-0b7d2e6f8a14")

_ROOM_LABELS = {
    "bedroom": "Bedroom",
    "livingRoom": "Living room",
    "kitchen": "Kitchen",
    "bathroom": "Bathroom",
    "diningRoom": "Dining room",
    "study": "Study",
    "utility": "Utility",
    "veranda": "Veranda",
    "garage": "Garage",
    "storeRoom": "Store room",
    "balcony": "Balcony",
    "staircase": "Staircase",
}

EXTENDED_ROOM_TYPES = Literal[
    "bedroom", "livingRoom", "kitchen", "bathroom",
    "diningRoom", "study", "utility", "veranda",
    "garage", "storeRoom", "balcony", "staircase",
]

_MESSAGES = {
    **REGULATION_DIAGNOSTIC_MESSAGES,
    "REGULATORY_EVIDENCE_MISSING": "Regulatory setback evidence is missing; generation needs review.",
    "REGULATORY_EVIDENCE_UNVERIFIED": "Regulatory setback evidence is unverified; generation needs review.",
    "REGULATORY_EVIDENCE_CONFLICTING": "Regulatory setback evidence conflicts; generation needs review.",
    "REVIEWED_SETBACK_SNAPSHOT_MISSING": "No reviewed setback snapshot is available for this input.",
    "GENERATION_UNAVAILABLE": "The geometry dependency is unavailable.",
    "GENERATION_FAILED": "Generation could not complete safely.",
    "SYNTHETIC_REGULATORY_EVIDENCE": "Setbacks come from a synthetic local fixture; no regulatory compliance is established.",
    "PHYSICAL_ACCESS_NOT_EVALUATED": "Doors, corridors and physical access were not evaluated.",
    "PHYSICAL_ACCESS_UNSATISFIABLE": "No layout lets every room be reached through doors from an entrance.",
    "OPENING_DIMENSIONS_DESIGN_PREFERENCE": "Door and window sizes are configurable design preferences, not regulatory minimums.",
    "ROOM_WITHOUT_EXTERNAL_WINDOW": "A habitable room has no external wall long enough for a window.",
    "ACCESS_THROUGH_BEDROOM": "Some rooms are reached through a bedroom.",
    "CIRCULATION_IS_RESIDUAL_SPACE": "Circulation is the unoccupied space inside the envelope, closed by generated exterior walls.",
    "ARCHITECTURAL_DESIGN_DEFAULTS": "Room sizes, corridor width and wall thicknesses are concept-design defaults, not statutory requirements.",
    "CONCEPT_REQUIRES_PROFESSIONAL_REVIEW": "This is a preliminary architectural concept and needs review by a qualified professional.",
    "ROOM_PROPORTION_ELONGATED": "A room is much longer than it is wide; review its proportions.",
    "FURNITURE_LAYOUT_INCOMPLETE": "Some required furniture could not be placed with clearance in at least one room.",
    "INSUFFICIENT_DIVERSITY": "Fewer than three acceptable and meaningfully different concepts could be produced; review the requirements.",
    "BUILDABLE_AREA_INSUFFICIENT": "The requested home does not fit inside the buildable area of this land.",
    "UNASSIGNED_ENCLOSED_SPACE": "The building would enclose space that belongs to no room or circulation.",
    "NET_TO_GROSS_BELOW_CONCEPT_GATE": "Too little of the building would be usable room area.",
    "CIRCULATION_SHARE_ABOVE_CONCEPT_GATE": "Corridors would take too much of the building area.",
    "ENTRANCE_NOT_PLACEABLE": "No exterior wall can take an entrance door.",
    "ROOM_NOT_CONNECTED_TO_CIRCULATION": "A room cannot be reached from the corridor.",
    "BEDROOM_PASS_THROUGH": "Another space can only be reached through a bedroom.",
    "DOOR_NARROWER_THAN_CONCEPT_MINIMUM": "A door is narrower than the concept-design minimum width.",
}

_D04_OUTCOME = {
    Status.INCONCLUSIVE: "NEEDS_REVIEW",
    Status.UNSUPPORTED: "UNSUPPORTED",
    Status.INVALID_GEOMETRY: "INFEASIBLE",
    Status.REQUIREMENTS_VIOLATION: "INFEASIBLE",
    Status.REGULATORY_NON_COMPLIANT: "INFEASIBLE",
}


class GenerationRunRequest(ContractModel):
    schemaVersion: Literal["captain-generation-run/1"]
    input: GenerationInput
    # The caller (C# API) asserts that the REVIEWED evidence in `input` is the explicit synthetic local fixture.
    syntheticReviewedSetbacks: StrictBool
    applicableConstraints: ApplicableRegulatoryConstraints | None = None


class ExtendedRoomSlot(ContractModel):
    slotId: NonNilUUID
    roomType: EXTENDED_ROOM_TYPES
    dimensions: RoomDimensions
    floorLevel: StrictInt = Field(default=0, ge=0, le=2)


class ExtendedRoomProgram(ContractModel):
    level: StrictInt = Field(ge=0, le=0)
    catalogueVersion: Literal["synthetic-fixture-v1", "residential-v2"]
    rooms: list[ExtendedRoomSlot] = Field(min_length=1, max_length=100)


class ExtendedGenerationInput(ContractModel):
    schemaVersion: Literal["m6-generation-input/0.1-draft"]
    projectId: NonNilUUID
    landRevisionId: NonNilUUID
    requirementsRevisionId: NonNilUUID
    land: MetricLand
    floorCount: StrictInt = Field(default=1, ge=1, le=3)
    roomProgram: ExtendedRoomProgram
    adjacencyPreferences: list[AdjacencyPreference] = Field(max_length=4950)
    regulatoryEvidence: RegulatoryEvidence
    seed: Seed


class ExtendedGenerationRunRequest(ContractModel):
    schemaVersion: Literal["captain-generation-run/2"]
    input: ExtendedGenerationInput
    syntheticReviewedSetbacks: StrictBool
    applicableConstraints: ApplicableRegulatoryConstraints | None = None


def _diagnostic(code: str, severity: str = "CRITICAL", message: str | None = None) -> Diagnostic:
    return Diagnostic(code=code, severity=severity, message=message or _MESSAGES.get(code) or "Generation did not succeed.")


def _envelope(request: GenerationInput, outcome: str, reason: str | None, diagnostics, alternatives=()) -> dict:
    """Build the wire document, then validate it with the unchanged GenerationResult contract in JSON mode.

    JSON mode is how the contract is consumed at the service boundary (UUID strings, ISO timestamps, nested
    objects), so strict validation applies exactly as for any client. An inconsistent envelope raises.
    """
    document = {
        "schemaVersion": RESULT_SCHEMA,
        "projectId": str(request.projectId),
        "landRevisionId": str(request.landRevisionId),
        "requirementsRevisionId": str(request.requirementsRevisionId),
        "outcome": outcome,
        "reasonCode": reason,
        "algorithmVersion": ALGORITHM_VERSION,
        "seed": request.seed,
        "alternatives": list(alternatives),
        "diagnostics": [d.model_dump(mode="json") for d in diagnostics],
    }
    return GenerationResult.model_validate_json(json.dumps(document)).model_dump(mode="json")


def _failure(request: GenerationInput, outcome: str, code: str, diagnostics=()) -> dict:
    if outcome == "UNAVAILABLE":
        code = "GENERATION_UNAVAILABLE"
    critical = [d for d in diagnostics if d.severity == "CRITICAL"]
    return _envelope(request, outcome, code, critical or [_diagnostic(code)])


def _id(*parts: object) -> UUID:
    return uuid5(_NAMESPACE, "|".join(str(part) for part in parts))


def _canonical_hash(value: object) -> str:
    return sha256(json.dumps(value, sort_keys=True, separators=(",", ":")).encode()).hexdigest()


def _geometry(request: GenerationInput, plan_id: UUID, rooms) -> dict:
    floor_id = _id(plan_id, "floor", 0)
    counters: Counter[str] = Counter()
    room_items, walls = [], []
    for room in sorted(rooms, key=lambda item: str(item.slot_id)):
        counters[room.room_type] += 1
        ring = [{"x": float(x), "y": float(y)} for x, y in room.ring]
        wall_ids = []
        for index, (start, end) in enumerate(room.walls):
            wall_id = _id(plan_id, room.slot_id, "wall", index)
            wall_ids.append(str(wall_id))
            walls.append({
                "id": str(wall_id),
                "start": {"x": float(start[0]), "y": float(start[1])},
                "end": {"x": float(end[0]), "y": float(end[1])},
                "thickness": NOMINAL_WALL_THICKNESS_M,
            })
        room_items.append({
            "id": str(_id(plan_id, room.slot_id, "room")),
            "name": f"{_ROOM_LABELS.get(room.room_type, room.room_type)} {counters[room.room_type]}",
            "type": room.room_type,
            "polygon": ring,
            "wallIds": wall_ids,
        })
    return {
        "schemaVersion": GEOMETRY_SCHEMA,
        "projectId": str(request.projectId),
        "planId": str(plan_id),
        "landRevisionId": str(request.landRevisionId),
        "requirementsRevisionId": str(request.requirementsRevisionId),
        "coordinateSystem": request.land.coordinateSystem.model_dump(mode="json"),
        "floors": [{"id": str(floor_id), "level": 0, "rooms": room_items, "walls": walls, "openings": []}],
    }


def _with_openings(geometry: dict, plan_id: UUID) -> list[tuple[str, str]]:
    """Doors (entrance + internal spanning tree) and windows; returns access/opening diagnostics."""
    return generate_openings(geometry["floors"][0], plan_id).diagnostics


def _alternative(request: GenerationInput, ordinal: int, candidate, validated_at: str) -> dict:
    revision = (request.projectId, request.landRevisionId, request.requirementsRevisionId)
    plan_id = _id(*revision, request.seed, ordinal, candidate.validation.candidate_id)
    geometry = _geometry(request, plan_id, candidate.rooms)
    access = _with_openings(geometry, plan_id)
    if any(severity == "CRITICAL" for _, severity in access):
        return None
    geometry_hash = _canonical_hash(geometry)
    area = sum((r.bounds[2] - r.bounds[0]) * (r.bounds[3] - r.bounds[1]) for r in candidate.rooms)
    layout_key = sorted((str(r.slot_id), tuple(float(v) for v in r.bounds)) for r in candidate.rooms)
    warnings = [
        _diagnostic("SYNTHETIC_REGULATORY_EVIDENCE", "WARNING").model_dump(mode="json"),
        _diagnostic("OPENING_DIMENSIONS_DESIGN_PREFERENCE", "WARNING").model_dump(mode="json"),
        *[_diagnostic(code, "WARNING").model_dump(mode="json") for code in dict.fromkeys(c for c, s in access if s == "WARNING")],
    ]
    return {
        "projectId": str(request.projectId),
        "landRevisionId": str(request.landRevisionId),
        "requirementsRevisionId": str(request.requirementsRevisionId),
        "alternativeId": str(_id(plan_id, "alternative")),
        "geometry": geometry,
        "metrics": {"floorAreaM2": float(area), "footprintAreaM2": float(area), "roomCount": len(candidate.rooms)},
        "validation": {
            "projectId": str(request.projectId),
            "landRevisionId": str(request.landRevisionId),
            "requirementsRevisionId": str(request.requirementsRevisionId),
            "validationId": str(_id(plan_id, "validation", geometry_hash)),
            "candidateId": str(plan_id),
            "geometryHash": geometry_hash,
            "geometryValid": True,
            "requirementsMatch": True,
            "regulatoryEvidenceStatus": "REVIEWED",
            "hasBlockingIssues": False,
            "validatorVersion": VALIDATOR_VERSION,
            "ruleSetVersion": request.regulatoryEvidence.ruleSetVersion,
            "validatedAtUtc": validated_at,
            "diagnostics": warnings,
        },
        "diversitySignature": {"version": DIVERSITY_VERSION, "value": _canonical_hash(layout_key)[:40]},
        "algorithmVersion": ALGORITHM_VERSION,
    }


def _vastu_score(rooms, bounds: tuple[float, float, float, float]) -> float:
    """Internal non-blocking compass preference heuristic for ordering distinct candidates. Never blocks or is shown."""
    min_x, min_y, max_x, max_y = bounds
    span_x = max(max_x - min_x, 1e-6)
    span_y = max(max_y - min_y, 1e-6)
    score = 0.0
    for room in rooms:
        x0, y0, x1, y1 = room.bounds
        nx = ((x0 + x1) * 0.5 - min_x) / span_x
        ny = ((y0 + y1) * 0.5 - min_y) / span_y
        if room.room_type == "kitchen":
            score += nx + (1.0 - ny)
        elif room.room_type in ("livingRoom", "veranda", "diningRoom"):
            score += nx + ny
        elif room.room_type in ("bedroom", "study"):
            score += (1.0 - nx) + (1.0 - ny)
        elif room.room_type in ("bathroom", "utility", "staircase"):
            score += (1.0 - nx) * 0.5 + (1.0 - ny) * 0.5
    return score


def _build_floor_geometry(plan_id: UUID, level: int, rooms) -> dict:
    floor_id = _id(plan_id, "floor", level)
    counters: Counter[str] = Counter()
    room_items, walls = [], []
    for room in sorted(rooms, key=lambda item: str(item.slot_id)):
        counters[room.room_type] += 1
        ring = [{"x": float(x), "y": float(y)} for x, y in room.ring]
        wall_ids = []
        for index, (start, end) in enumerate(room.walls):
            wall_id = _id(plan_id, level, room.slot_id, "wall", index)
            wall_ids.append(str(wall_id))
            walls.append({
                "id": str(wall_id),
                "start": {"x": float(start[0]), "y": float(start[1])},
                "end": {"x": float(end[0]), "y": float(end[1])},
                "thickness": NOMINAL_WALL_THICKNESS_M,
            })
        room_items.append({
            "id": str(_id(plan_id, level, room.slot_id, "room")),
            "name": f"{_ROOM_LABELS.get(room.room_type, room.room_type)} {counters[room.room_type]}",
            "type": room.room_type,
            "polygon": ring,
            "wallIds": wall_ids,
        })
    return {"id": str(floor_id), "level": level, "rooms": room_items, "walls": walls, "openings": []}


def _place_floor_rooms(footprint, slots: list[ExtendedRoomSlot], adjacency: list[AdjacencyPreference], limits: SearchLimits) -> tuple[PlacedRoom, ...] | None:
    if not slots:
        return ()
    specs = {
        slot.slotId: Room(slot=slot, area=slot.dimensions.minWidthM * slot.dimensions.minDepthM, rotate=True)
        for slot in slots
    }
    slot_ids = set(specs)
    rules = []
    seen_pairs = set()
    for pref in adjacency:
        if pref.fromSlotId in slot_ids and pref.toSlotId in slot_ids:
            pair = (pref.fromSlotId, pref.toSlotId) if pref.fromSlotId < pref.toSlotId else (pref.toSlotId, pref.fromSlotId)
            if pair not in seen_pairs:
                seen_pairs.add(pair)
                rules.append(Rule(pair=pair, adjacent=(pref.relationship == "adjacent"), mandatory=False))
    placed = Search(footprint=footprint, specs=specs, rules=tuple(rules), limits=limits).run()
    return placed if len(placed) == len(specs) else None


def _run_extended_generation(run: ExtendedGenerationRunRequest) -> dict:
    from shapely.geometry import box

    request = run.input
    evidence = request.regulatoryEvidence
    if evidence.status != "REVIEWED":
        return _failure(request, "NEEDS_REVIEW", "REGULATORY_EVIDENCE_" + evidence.status)
    if not run.syntheticReviewedSetbacks:
        return _failure(request, "NEEDS_REVIEW", "REVIEWED_SETBACK_SNAPSHOT_MISSING")

    try:
        parcel = validate_confirmed_parcel(
            ConfirmedMetricParcel(projectId=request.projectId, landRevisionId=request.landRevisionId, land=request.land),
            request.projectId, request.landRevisionId,
        )
        distances, _ = _setback_rules(evidence, len(parcel.edges))
        footprint = build_footprint(parcel, distances).candidate
    except ImportError:
        return _failure(request, "UNAVAILABLE", "GENERATION_UNAVAILABLE")
    except ParcelError as error:
        code = str(error)
        return _failure(request, "UNSUPPORTED" if code.endswith("_UNSUPPORTED") else "INFEASIBLE", code)
    except FootprintError as error:
        return _failure(request, "INFEASIBLE" if str(error) == "EMPTY_BUILDABLE_REGION" else "NEEDS_REVIEW", str(error))
    except Exception:
        return _failure(request, "NEEDS_REVIEW", "GENERATION_FAILED")

    if footprint.is_empty or footprint.area <= 0:
        return _failure(request, "INFEASIBLE", "EMPTY_BUILDABLE_REGION")

    if run.applicableConstraints is not None:
        feas = evaluate_feasibility_constraints(
            land_area_m2=float(parcel.polygon.area),
            buildable_area_m2=float(footprint.area),
            ground_required_m2=sum(s.dimensions.minWidthM * s.dimensions.minDepthM for s in request.roomProgram.rooms if s.floorLevel == 0),
            total_required_m2=sum(s.dimensions.minWidthM * s.dimensions.minDepthM for s in request.roomProgram.rooms),
            floor_count=request.floorCount,
            constraints=run.applicableConstraints,
            parking_count=sum(1 for s in request.roomProgram.rooms if s.roomType == "garage"),
            room_min_areas_and_widths=[
                (s.roomType, s.dimensions.minWidthM * s.dimensions.minDepthM, min(s.dimensions.minWidthM, s.dimensions.minDepthM))
                for s in request.roomProgram.rooms
            ],
        )
        if feas.review_codes:
            return _failure(request, "NEEDS_REVIEW", feas.review_codes[0])
        if feas.blocking_codes:
            return _failure(request, "INFEASIBLE", feas.blocking_codes[0])

    by_level: dict[int, list[ExtendedRoomSlot]] = {}
    for slot in request.roomProgram.rooms:
        by_level.setdefault(slot.floorLevel, []).append(slot)
    ground_slots = by_level.get(0, [])
    if not ground_slots:
        return _failure(request, "INFEASIBLE", "ROOM_PROGRAM_SIZE_UNSUPPORTED")
    ground_required = sum(s.dimensions.minWidthM * s.dimensions.minDepthM for s in ground_slots)
    if ground_required > footprint.area + 1e-6:
        return _failure(request, "INFEASIBLE", "BUILDABLE_AREA_INSUFFICIENT")

    limits = SearchLimits()
    seed_rooms = _place_floor_rooms(footprint, ground_slots, request.adjacencyPreferences, limits)
    if seed_rooms is None:
        return _failure(request, "NEEDS_REVIEW", "D03_PLACEMENT_NOT_FOUND")
    seed_rooms = canonical_rooms(seed_rooms)

    # Collect valid pairwise-distinct ground variants that also pass upper floors + openings.
    candidates = []
    seen = set()
    validated_at = datetime.now(timezone.utc).isoformat(timespec="microseconds").replace("+00:00", "Z")
    xs = [float(p.x) for p in request.land.boundary.exterior]
    ys = [float(p.y) for p in request.land.boundary.exterior]
    land_bounds = (min(xs), min(ys), max(xs), max(ys)) if xs and ys else (0.0, 0.0, 1.0, 1.0)

    valid_ground_nodes: list[tuple[tuple[PlacedRoom, ...], frozenset, list[tuple[int, tuple[PlacedRoom, ...]]]]] = []
    scores: dict[tuple[int, int], object] = {}
    any_upper_failed = False
    any_access_failed = False
    compliance_failure_code: str | None = None

    for rooms in _variants(seed_rooms, footprint.bounds):
        rooms = canonical_rooms(rooms)
        if rooms in seen:
            continue
        if len(seen) >= 96:
            break
        seen.add(rooms)
        boxes = [box(*r.bounds) for r in rooms]
        if any(not footprint.covers(b) for b in boxes):
            continue
        if any(boxes[i].intersection(boxes[j]).area > 1e-6 for i in range(len(boxes)) for j in range(i + 1, len(boxes))):
            continue

        # Place any upper floors cleanly aligned with ground staircase.
        ground_stair = next((r for r in rooms if r.room_type == "staircase"), None)
        floor_layouts: list[tuple[int, tuple[PlacedRoom, ...]]] = [(0, rooms)]
        upper_ok = True
        for level in range(1, request.floorCount):
            level_slots = by_level.get(level, [])
            if not level_slots:
                continue
            stair_slot = next((s for s in level_slots if s.roomType == "staircase"), None)
            other_slots = [s for s in level_slots if s is not stair_slot]
            pinned: list[PlacedRoom] = []
            avail_footprint = footprint
            if stair_slot is not None and ground_stair is not None:
                sx0, sy0, sx1, sy1 = ground_stair.bounds
                pinned.append(PlacedRoom(stair_slot.slotId, "staircase", (sx0, sy0, sx1, sy1), ground_stair.rotated))
                avail_footprint = footprint.difference(box(sx0, sy0, sx1, sy1))
            elif stair_slot is not None:
                other_slots.insert(0, stair_slot)
            placed_upper = _place_floor_rooms(avail_footprint, other_slots, request.adjacencyPreferences, limits)
            if placed_upper is None:
                upper_ok = False
                break
            floor_layouts.append((level, canonical_rooms(tuple([*pinned, *placed_upper]))))
        if not upper_ok:
            any_upper_failed = True
            continue

        # Ensure physical access on every floor.
        preview_plan_id = _id(request.projectId, request.landRevisionId, request.requirementsRevisionId, request.seed, "probe", len(seen))
        floor_dicts = []
        access_diags: list[tuple[str, str]] = []
        access_ok = True
        for level, fl_rooms in floor_layouts:
            fdict = _build_floor_geometry(preview_plan_id, level, fl_rooms)
            res = generate_openings(fdict, preview_plan_id, require_outside_entrance=(level == 0))
            if any(sev == "CRITICAL" for _, sev in res.diagnostics):
                access_ok = False
                break
            access_diags.extend(res.diagnostics)
            floor_dicts.append(fdict)
        if not access_ok:
            any_access_failed = True
            continue

        if run.applicableConstraints is not None:
            comp = evaluate_plan_compliance(
                land_area_m2=float(parcel.polygon.area),
                floors=floor_dicts,
                constraints=run.applicableConstraints,
            )
            if comp.blocking_codes:
                compliance_failure_code = compliance_failure_code or comp.blocking_codes[0]
                continue

        topology_walls = []
        for i in range(len(rooms)):
            for j in range(i + 1, len(rooms)):
                wlen = _shared_wall(rooms[i].bounds, rooms[j].bounds)
                if wlen > 1e-6 and wlen + 1e-6 >= limits.minSharedWallM:
                    pair = (rooms[i].slot_id, rooms[j].slot_id) if rooms[i].slot_id < rooms[j].slot_id else (rooms[j].slot_id, rooms[i].slot_id)
                    topology_walls.append(pair)
        topology = frozenset(topology_walls)

        idx = len(valid_ground_nodes)
        neighbors = []
        for prior, (other_rooms, other_topo, _) in enumerate(valid_ground_nodes):
            metric = compare_layouts(rooms, other_rooms, topology, other_topo, footprint.bounds)
            if metric.distinct:
                scores[prior, idx] = metric
                neighbors.append(prior)
        found_triple = None
        for a_i in range(len(neighbors)):
            for b_i in range(a_i + 1, len(neighbors)):
                if (neighbors[a_i], neighbors[b_i]) in scores:
                    found_triple = (valid_ground_nodes[neighbors[a_i]], valid_ground_nodes[neighbors[b_i]], (rooms, topology, floor_layouts))
                    break
            if found_triple:
                break
        valid_ground_nodes.append((rooms, topology, floor_layouts))
        if found_triple:
            chosen = sorted(
                enumerate(found_triple),
                key=lambda item: (-_vastu_score(item[1][0], land_bounds), item[0]),
            )
            for ordinal, (_, (g_rooms, _, fls)) in enumerate(chosen):
                revision = (request.projectId, request.landRevisionId, request.requirementsRevisionId)
                candidate_sig = _canonical_hash([[level, [[str(r.slot_id), tuple(float(v) for v in r.bounds)] for r in fl_rooms]] for level, fl_rooms in fls])
                plan_id = _id(*revision, request.seed, ordinal, candidate_sig)
                final_floors = []
                all_access_warnings = []
                for level, fl_rooms in fls:
                    fdict = _build_floor_geometry(plan_id, level, fl_rooms)
                    res = generate_openings(fdict, plan_id, require_outside_entrance=(level == 0))
                    if any(sev == "CRITICAL" for _, sev in res.diagnostics):
                        return _failure(request, "INFEASIBLE", "PHYSICAL_ACCESS_UNSATISFIABLE")
                    all_access_warnings.extend(c for c, s in res.diagnostics if s == "WARNING")
                    final_floors.append(fdict)
                geometry = {
                    "schemaVersion": GEOMETRY_SCHEMA,
                    "projectId": str(request.projectId),
                    "planId": str(plan_id),
                    "landRevisionId": str(request.landRevisionId),
                    "requirementsRevisionId": str(request.requirementsRevisionId),
                    "coordinateSystem": request.land.coordinateSystem.model_dump(mode="json"),
                    "floors": final_floors,
                }
                geometry_hash = _canonical_hash(geometry)
                total_area = sum((r.bounds[2] - r.bounds[0]) * (r.bounds[3] - r.bounds[1]) for _, fl_rooms in fls for r in fl_rooms)
                ground_area = sum((r.bounds[2] - r.bounds[0]) * (r.bounds[3] - r.bounds[1]) for r in g_rooms)
                total_rooms = sum(len(fl_rooms) for _, fl_rooms in fls)
                warnings = [
                    _diagnostic("SYNTHETIC_REGULATORY_EVIDENCE", "WARNING").model_dump(mode="json"),
                    _diagnostic("OPENING_DIMENSIONS_DESIGN_PREFERENCE", "WARNING").model_dump(mode="json"),
                    *[_diagnostic(code, "WARNING").model_dump(mode="json") for code in dict.fromkeys(all_access_warnings)],
                ]
                candidates.append({
                    "projectId": str(request.projectId),
                    "landRevisionId": str(request.landRevisionId),
                    "requirementsRevisionId": str(request.requirementsRevisionId),
                    "alternativeId": str(_id(plan_id, "alternative")),
                    "geometry": geometry,
                    "metrics": {"floorAreaM2": float(total_area), "footprintAreaM2": float(ground_area), "roomCount": total_rooms},
                    "validation": {
                        "projectId": str(request.projectId),
                        "landRevisionId": str(request.landRevisionId),
                        "requirementsRevisionId": str(request.requirementsRevisionId),
                        "validationId": str(_id(plan_id, "validation", geometry_hash)),
                        "candidateId": str(plan_id),
                        "geometryHash": geometry_hash,
                        "geometryValid": True,
                        "requirementsMatch": True,
                        "regulatoryEvidenceStatus": "REVIEWED",
                        "hasBlockingIssues": False,
                        "validatorVersion": VALIDATOR_VERSION,
                        "ruleSetVersion": request.regulatoryEvidence.ruleSetVersion,
                        "validatedAtUtc": validated_at,
                        "diagnostics": warnings,
                    },
                    "diversitySignature": {"version": DIVERSITY_VERSION, "value": candidate_sig[:40]},
                    "algorithmVersion": ALGORITHM_VERSION,
                })
            warning = _diagnostic("SYNTHETIC_REGULATORY_EVIDENCE", "WARNING")
            return _envelope(request, "SUCCESS", None, [warning], candidates)

    if not valid_ground_nodes and compliance_failure_code is not None:
        return _failure(request, "INFEASIBLE", compliance_failure_code)
    if not valid_ground_nodes and any_upper_failed:
        return _failure(request, "INFEASIBLE", "UPPER_FLOOR_LAYOUT_UNSATISFIABLE")
    if not valid_ground_nodes and any_access_failed:
        return _failure(request, "INFEASIBLE", "PHYSICAL_ACCESS_UNSATISFIABLE")
    return _failure(request, "NEEDS_REVIEW", "INSUFFICIENT_DIVERSITY")


ARCH_ALGORITHM_VERSION = "bm-architectural-engine/2"
ARCH_DIVERSITY_VERSION = "bm-topology-diversity/2"
_ARCH_INFEASIBLE = {"BUILDABLE_AREA_INSUFFICIENT", "ROOM_PROGRAM_SIZE_UNSUPPORTED", "UPPER_FLOOR_LAYOUT_UNSATISFIABLE"}


def _legacy_engine_requested() -> bool:
    """Rollback switch: BM_GENERATION_ENGINE=legacy restores the captain-generation-adapter/1+d04 behaviour."""
    import os
    return os.environ.get("BM_GENERATION_ENGINE", "").strip().lower() == "legacy"


def _run_architectural(run: Union[GenerationRunRequest, ExtendedGenerationRunRequest]) -> dict:
    from app.architecture.engine import generate_concepts

    request = run.input
    evidence = request.regulatoryEvidence
    if evidence.status != "REVIEWED":
        return _failure(request, "NEEDS_REVIEW", "REGULATORY_EVIDENCE_" + evidence.status)
    if not run.syntheticReviewedSetbacks:
        return _failure(request, "NEEDS_REVIEW", "REVIEWED_SETBACK_SNAPSHOT_MISSING")
    try:
        parcel = validate_confirmed_parcel(
            ConfirmedMetricParcel(projectId=request.projectId, landRevisionId=request.landRevisionId, land=request.land),
            request.projectId, request.landRevisionId,
        )
        distances, _ = _setback_rules(evidence, len(parcel.edges))
        buildable = build_footprint(parcel, distances).candidate
    except ImportError:
        return _failure(request, "UNAVAILABLE", "GENERATION_UNAVAILABLE")
    except ParcelError as error:
        code = str(error)
        return _failure(request, "UNSUPPORTED" if code.endswith("_UNSUPPORTED") else "INFEASIBLE", code)
    except FootprintError as error:
        return _failure(request, "INFEASIBLE" if str(error) == "EMPTY_BUILDABLE_REGION" else "NEEDS_REVIEW", str(error))
    except Exception:
        return _failure(request, "NEEDS_REVIEW", "GENERATION_FAILED")
    if buildable.is_empty or buildable.area <= 0:
        return _failure(request, "INFEASIBLE", "EMPTY_BUILDABLE_REGION")

    slots = list(request.roomProgram.rooms)
    floor_count = getattr(request, "floorCount", 1)
    if any(getattr(s, "floorLevel", 0) >= floor_count for s in slots):
        return _failure(request, "INFEASIBLE", "UPPER_FLOOR_LAYOUT_UNSATISFIABLE")
    if run.applicableConstraints is not None:
        feas = evaluate_feasibility_constraints(
            land_area_m2=float(parcel.polygon.area),
            buildable_area_m2=float(buildable.area),
            ground_required_m2=sum(s.dimensions.minWidthM * s.dimensions.minDepthM for s in slots if getattr(s, "floorLevel", 0) == 0),
            total_required_m2=sum(s.dimensions.minWidthM * s.dimensions.minDepthM for s in slots),
            floor_count=floor_count,
            constraints=run.applicableConstraints,
            parking_count=sum(1 for s in slots if s.roomType == "garage"),
            room_min_areas_and_widths=[
                (s.roomType, s.dimensions.minWidthM * s.dimensions.minDepthM, min(s.dimensions.minWidthM, s.dimensions.minDepthM))
                for s in slots
            ],
        )
        if feas.review_codes:
            return _failure(request, "NEEDS_REVIEW", feas.review_codes[0])
        if feas.blocking_codes:
            return _failure(request, "INFEASIBLE", feas.blocking_codes[0])

    revision = (request.projectId, request.landRevisionId, request.requirementsRevisionId)

    def id_factory(strategy: str):
        plan_id = _id(*revision, request.seed, ARCH_ALGORITHM_VERSION, strategy)
        return lambda *parts: str(_id(plan_id, *parts))

    result = generate_concepts(slots=slots, buildable=buildable, id_factory=id_factory)
    if result.failure is not None:
        outcome = "INFEASIBLE" if result.failure in _ARCH_INFEASIBLE else "NEEDS_REVIEW"
        return _failure(request, outcome, result.failure)

    return _architectural_document(request, float(parcel.polygon.area), result.concepts, slots, run.applicableConstraints)



def _architectural_document(request, land_area: float, concepts, slots, applicable_constraints,
                            extra_warnings: tuple[tuple[str, str | None], ...] = (),
                            rule_set_version: str | None = None, algorithm_version: str = ARCH_ALGORITHM_VERSION) -> dict:
    """Shared V2/V3 builder: concept floors -> validated GenerationResult (or a failure document)."""
    from app.architecture.assessment import plan_metrics

    revision = (request.projectId, request.landRevisionId, request.requirementsRevisionId)
    validated_at = datetime.now(timezone.utc).isoformat(timespec="microseconds").replace("+00:00", "Z")
    alternatives = []
    for concept in concepts:
        plan_id = _id(*revision, request.seed, ARCH_ALGORITHM_VERSION, concept.strategy)
        geometry = {
            "schemaVersion": GEOMETRY_SCHEMA,
            "projectId": str(request.projectId),
            "planId": str(plan_id),
            "landRevisionId": str(request.landRevisionId),
            "requirementsRevisionId": str(request.requirementsRevisionId),
            "coordinateSystem": request.land.coordinateSystem.model_dump(mode="json"),
            "floors": concept.floors,
        }
        if applicable_constraints is not None:
            comp = evaluate_plan_compliance(land_area_m2=land_area, floors=concept.floors, constraints=applicable_constraints)
            if comp.review_codes:
                return _failure(request, "NEEDS_REVIEW", comp.review_codes[0])
            if comp.blocking_codes:
                return _failure(request, "INFEASIBLE", comp.blocking_codes[0])
        metrics = plan_metrics(geometry)
        placed = sum(1 for f in concept.floors for r in f["rooms"] if r["type"] != "hallway")
        geometry_hash = _canonical_hash(geometry)
        warnings = [
            _diagnostic("SYNTHETIC_REGULATORY_EVIDENCE", "WARNING"),
            _diagnostic("OPENING_DIMENSIONS_DESIGN_PREFERENCE", "WARNING"),
            _diagnostic("ARCHITECTURAL_DESIGN_DEFAULTS", "WARNING"),
            _diagnostic("CONCEPT_REQUIRES_PROFESSIONAL_REVIEW", "WARNING"),
            *[_diagnostic(code, "WARNING") for code in concept.warnings],
            *[_diagnostic(code, "WARNING", message) for code, message in extra_warnings],
        ]
        alternatives.append({
            "projectId": str(request.projectId),
            "landRevisionId": str(request.landRevisionId),
            "requirementsRevisionId": str(request.requirementsRevisionId),
            "alternativeId": str(_id(plan_id, "alternative")),
            "geometry": geometry,
            "metrics": {
                "floorAreaM2": round(metrics.grossFloorAreaM2, 2),
                "footprintAreaM2": round(metrics.footprintM2, 2),
                "roomCount": sum(len(f["rooms"]) for f in concept.floors),  # all spaces, incl. hallways
            },
            "validation": {
                "projectId": str(request.projectId),
                "landRevisionId": str(request.landRevisionId),
                "requirementsRevisionId": str(request.requirementsRevisionId),
                "validationId": str(_id(plan_id, "validation", geometry_hash)),
                "candidateId": str(plan_id),
                "geometryHash": geometry_hash,
                "geometryValid": True,
                "requirementsMatch": placed == len(slots),
                "regulatoryEvidenceStatus": "REVIEWED",
                "hasBlockingIssues": False,
                "validatorVersion": "bm-architectural-validation/2",
                "ruleSetVersion": rule_set_version or request.regulatoryEvidence.ruleSetVersion,
                "validatedAtUtc": validated_at,
                "diagnostics": [d.model_dump(mode="json") for d in warnings],
            },
            "diversitySignature": {"version": ARCH_DIVERSITY_VERSION, "value": _canonical_hash(repr(concept.signature))[:40]},
            "algorithmVersion": algorithm_version,
        })
        if placed != len(slots):
            return _failure(request, "NEEDS_REVIEW", "GENERATION_FAILED")
    document = {
        "schemaVersion": RESULT_SCHEMA,
        "projectId": str(request.projectId),
        "landRevisionId": str(request.landRevisionId),
        "requirementsRevisionId": str(request.requirementsRevisionId),
        "outcome": "SUCCESS",
        "reasonCode": None,
        "algorithmVersion": algorithm_version,
        "seed": request.seed,
        "alternatives": alternatives,
        "diagnostics": [_diagnostic("SYNTHETIC_REGULATORY_EVIDENCE", "WARNING").model_dump(mode="json")],
    }
    return GenerationResult.model_validate_json(json.dumps(document)).model_dump(mode="json")


def run_generation(run: Union[GenerationRunRequest, ExtendedGenerationRunRequest]) -> dict:
    if not _legacy_engine_requested():
        return _run_architectural(run)
    if isinstance(run, ExtendedGenerationRunRequest):
        return _run_extended_generation(run)
    request = run.input
    evidence = request.regulatoryEvidence
    if evidence.status != "REVIEWED":
        return _failure(request, "NEEDS_REVIEW", "REGULATORY_EVIDENCE_" + evidence.status)
    if not run.syntheticReviewedSetbacks:
        return _failure(request, "NEEDS_REVIEW", "REVIEWED_SETBACK_SNAPSHOT_MISSING")

    revision = dict(projectId=request.projectId, landRevisionId=request.landRevisionId,
                    requirementsRevisionId=request.requirementsRevisionId)
    confirmed = ConfirmedMetricParcel(projectId=request.projectId, landRevisionId=request.landRevisionId, land=request.land)
    snapshot = ReviewedSetbackSnapshot(**revision, synthetic=True, regulatoryEvidence=evidence)
    assumptions = AreaAssumptions(**revision, roomProgram=request.roomProgram, additionalSpaceAreasM2=[],
                                  assumptionReference="captain-room-minimum-sum-v1")
    feasibility = assess_feasibility(request, confirmed_parcel=confirmed, reviewed_setbacks=snapshot,
                                     area_assumptions=assumptions)
    status = feasibility.result.status
    if status != "FEASIBLE":
        diagnostics = feasibility.result.diagnostics
        codes = [d.code for d in diagnostics if d.severity == "CRITICAL"]
        if "FOOTPRINT_DEPENDENCY_UNAVAILABLE" in codes:
            return _failure(request, "UNAVAILABLE", "GENERATION_UNAVAILABLE")
        outcome = {"INFEASIBLE": "INFEASIBLE", "UNSUPPORTED": "UNSUPPORTED"}.get(status, "NEEDS_REVIEW")
        return _failure(request, outcome, codes[0] if codes else "GENERATION_FAILED", diagnostics)

    if run.applicableConstraints is not None:
        feas_check = evaluate_plan_compliance(
            land_area_m2=float(feasibility.result.landAreaM2),
            floors=[{
                "level": 0,
                "rooms": [
                    {
                        "type": slot.roomType,
                        "polygon": [
                            {"x": 0.0, "y": 0.0},
                            {"x": slot.dimensions.minWidthM, "y": 0.0},
                            {"x": slot.dimensions.minWidthM, "y": slot.dimensions.minDepthM},
                            {"x": 0.0, "y": slot.dimensions.minDepthM},
                            {"x": 0.0, "y": 0.0},
                        ],
                        "wallIds": [],
                    }
                    for slot in request.roomProgram.rooms
                ],
                "openings": [],
            }],
            constraints=run.applicableConstraints.model_copy(update={"requireNaturalLightingWindow": False}),
        )
        if feas_check.review_codes:
            return _failure(request, "NEEDS_REVIEW", feas_check.review_codes[0])
        if feas_check.blocking_codes:
            return _failure(request, "INFEASIBLE", feas_check.blocking_codes[0])

    requirements = PlacementRequirements(
        **revision, catalogueVersion="synthetic-fixture-v1", unit="m", level=0,
        roomCounts=dict(Counter(slot.roomType for slot in request.roomProgram.rooms)),
        slots=[SlotPlacementPolicy(slotId=slot.slotId,
                                   requiredAreaM2=slot.dimensions.minWidthM * slot.dimensions.minDepthM,
                                   allowRotation=True)
               for slot in request.roomProgram.rooms],
        optionalPairs=[(p.fromSlotId, p.toSlotId) for p in request.adjacencyPreferences],
    )
    generation = generate_alternatives(
        request, PlacementAssessment(feasibility, evidence), requirements,
        confirmed_parcel=confirmed, reviewed_setbacks=snapshot, mandatory_kinds=("setback",),
        physical_access_required=False,
    )
    if generation.status == Status.DEPENDENCY_UNAVAILABLE:
        return _failure(request, "UNAVAILABLE", "GENERATION_UNAVAILABLE")
    if generation.status != Status.VALID or len(generation.candidates) != 3:
        return _failure(request, _D04_OUTCOME.get(generation.status, "NEEDS_REVIEW"), generation.code)

    validated_at = datetime.now(timezone.utc).isoformat(timespec="microseconds").replace("+00:00", "Z")
    xs = [float(p.x) for p in request.land.boundary.exterior]
    ys = [float(p.y) for p in request.land.boundary.exterior]
    bounds = (min(xs), min(ys), max(xs), max(ys)) if xs and ys else (0.0, 0.0, 1.0, 1.0)
    ranked = sorted(
        enumerate(generation.candidates),
        key=lambda item: (-_vastu_score(item[1].rooms, bounds), item[0]),
    )
    alternatives = [_alternative(request, index, candidate, validated_at)
                    for index, (_, candidate) in enumerate(ranked)]
    if any(alternative is None for alternative in alternatives):
        # Truthful failure: never return a layout whose rooms cannot all be reached.
        return _failure(request, "INFEASIBLE", "PHYSICAL_ACCESS_UNSATISFIABLE")
    if run.applicableConstraints is not None:
        land_area = float(feasibility.result.landAreaM2)
        for alternative in alternatives:
            comp = evaluate_plan_compliance(
                land_area_m2=land_area,
                floors=alternative["geometry"]["floors"],
                constraints=run.applicableConstraints,
            )
            if comp.review_codes:
                return _failure(request, "NEEDS_REVIEW", comp.review_codes[0])
            if comp.blocking_codes:
                return _failure(request, "INFEASIBLE", comp.blocking_codes[0])
    warning = _diagnostic("SYNTHETIC_REGULATORY_EVIDENCE", "WARNING")
    return _envelope(request, "SUCCESS", None, [warning], alternatives)
