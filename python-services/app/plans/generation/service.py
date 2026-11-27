"""D05 real Python plan generation service combining D02, D03, D04, and M3 geometry checks."""

from collections import Counter
from datetime import datetime, timezone
from hashlib import sha256
from math import fsum
from typing import Callable
from uuid import NAMESPACE_URL, UUID, uuid5

from app.geometry import layout_validation as d04
from app.geometry.footprint.area import AreaAssumptions
from app.geometry.footprint.contracts import Diagnostic
from app.geometry.footprint.feasibility import (
    FeasibilityAssessment,
    ReviewedSetbackSnapshot,
    assess_feasibility,
)
from app.geometry.footprint.parcel import ConfirmedMetricParcel
from app.geometry.placement.contracts import (
    PlacementAssessment,
    PlacementRequirements,
    SearchLimits,
    SlotPlacementPolicy,
)
from app.geometry.placement.engine import PlacedRoom
from app.plan_editor.schemas.geometry import (
    DRAFT_SCHEMA_VERSION,
    CoordinatePoint,
    CoordinateSystem,
    Floor,
    PlanGeometry,
    Room,
    Wall,
)
from app.plans.generation.contracts import (
    AlternativeMetrics,
    DiversitySignature,
    GenerationAlternative,
    GenerationInput,
    GenerationResult,
)
from app.validation.contracts import ValidationResult
from app.validation.geometry_checks import validate_plan_geometry

ALGORITHM_VERSION = "m6-d05-d04-v1"
VALIDATOR_VERSION = "m6-d05-generation/1"
DIVERSITY_SIGNATURE_VERSION = "m6-d04-diversity-v1"
AREA_ASSUMPTION_REFERENCE = "m6-generation-min-room-area-v1"
DEFAULT_WALL_THICKNESS_M = 0.15

_MESSAGES: dict[str, str] = {
    "GENERATION_UNAVAILABLE": "Plan generation is unavailable.",
    "BUILDABLE_AREA_INSUFFICIENT": "The available buildable area is insufficient.",
    "INSUFFICIENT_DISTINCT_ALTERNATIVES": "The search produced too few distinct alternatives.",
    "SEARCH_EXHAUSTED": "The generation search ended without a result.",
    "POLYGON_INVALID": "A polygon failed structural validation.",
    "WALL_TOPOLOGY_INVALID": "Wall topology is invalid.",
    "ROOM_REQUIREMENT_UNMET": "A room requirement is unmet.",
    "SETBACK_EVIDENCE_MISSING": "Setback evidence is missing.",
    "REGULATORY_EVIDENCE_CONFLICT": "Regulatory evidence conflicts.",
    "GENERATION_FAILED": "Plan generation failed.",
}


def _det_uuid(tag: str, *parts: object) -> UUID:
    material = "|".join([tag, *(str(part) for part in parts)])
    return uuid5(NAMESPACE_URL, f"buildmind:m6:d05:{material}")


def _critical(code: str, message: str | None = None) -> Diagnostic:
    safe_message = message or _MESSAGES.get(code) or "Plan generation could not complete."
    return Diagnostic(
        code=code,
        severity="CRITICAL",
        message=safe_message,
        path=None,
        relatedEntityIds=[],
        sourceReferenceIds=[],
    )


def _failure_result(
    request: GenerationInput,
    outcome: str,
    reason_code: str,
    diagnostics: list[Diagnostic] | None = None,
) -> GenerationResult:
    items = list(diagnostics or [])
    if not any(item.code == reason_code and item.severity == "CRITICAL" for item in items):
        items = [_critical(reason_code), *[
            Diagnostic(
                code=item.code,
                severity="CRITICAL",
                message=item.message,
                path=item.path,
                relatedEntityIds=item.relatedEntityIds,
                sourceReferenceIds=item.sourceReferenceIds,
            )
            if item.code == reason_code and item.severity != "CRITICAL"
            else item
            for item in items
        ]]
    return GenerationResult(
        schemaVersion="m6-generation-result/0.1-draft",
        projectId=request.projectId,
        landRevisionId=request.landRevisionId,
        requirementsRevisionId=request.requirementsRevisionId,
        outcome=outcome,  # type: ignore[arg-type]
        reasonCode=reason_code,
        algorithmVersion=None,
        seed=request.seed,
        alternatives=[],
        diagnostics=items,
    )


def _map_feasibility_failure(
    request: GenerationInput, assessment: FeasibilityAssessment
) -> GenerationResult:
    diagnostics = list(assessment.result.diagnostics)
    codes = [item.code for item in diagnostics]
    if "FOOTPRINT_DEPENDENCY_UNAVAILABLE" in codes:
        return _failure_result(request, "UNAVAILABLE", "GENERATION_UNAVAILABLE")
    if "BUILDABLE_AREA_INSUFFICIENT" in codes or "EMPTY_BUILDABLE_REGION" in codes:
        return _failure_result(request, "INFEASIBLE", "BUILDABLE_AREA_INSUFFICIENT")
    if "POLYGON_INVALID" in codes:
        return _failure_result(request, "FAILED", "POLYGON_INVALID", diagnostics)
    if assessment.result.status == "UNSUPPORTED":
        reason = codes[0] if codes else "GEOMETRY_UNSUPPORTED"
        return _failure_result(request, "UNSUPPORTED", reason, diagnostics)
    if "REGULATORY_EVIDENCE_CONFLICT" in codes:
        return _failure_result(request, "NEEDS_REVIEW", "REGULATORY_EVIDENCE_CONFLICT", diagnostics)
    if "SETBACK_EVIDENCE_MISSING" in codes or "SETBACK_EVIDENCE_UNVERIFIED" in codes:
        return _failure_result(request, "NEEDS_REVIEW", "SETBACK_EVIDENCE_MISSING", diagnostics)
    reason = codes[0] if codes else "GENERATION_FAILED"
    return _failure_result(request, "NEEDS_REVIEW", reason, diagnostics)


def _map_d04_failure(request: GenerationInput, generation: d04.Generation) -> GenerationResult:
    if generation.status == d04.Status.DEPENDENCY_UNAVAILABLE:
        return _failure_result(request, "UNAVAILABLE", "GENERATION_UNAVAILABLE")
    if generation.status == d04.Status.UNSUPPORTED:
        return _failure_result(request, "UNSUPPORTED", generation.code)
    if generation.status == d04.Status.INVALID_GEOMETRY:
        code = "POLYGON_INVALID" if generation.code == "POLYGON_INVALID" else generation.code
        return _failure_result(request, "FAILED", code)
    if generation.status == d04.Status.REGULATORY_NON_COMPLIANT:
        return _failure_result(request, "FAILED", generation.code)
    if generation.status == d04.Status.REQUIREMENTS_VIOLATION:
        return _failure_result(request, "FAILED", "ROOM_REQUIREMENT_UNMET")
    if generation.status == d04.Status.INCONCLUSIVE:
        if generation.code in ("INSUFFICIENT_DIVERSITY", "VARIANT_LIMIT_REACHED"):
            return _failure_result(request, "FAILED", "INSUFFICIENT_DISTINCT_ALTERNATIVES")
        if generation.code == "D03_PLACEMENT_NOT_FOUND":
            return _failure_result(request, "FAILED", "SEARCH_EXHAUSTED")
        return _failure_result(request, "NEEDS_REVIEW", generation.code)
    return _failure_result(request, "FAILED", "GENERATION_FAILED")


def _split_room_walls(
    rooms: tuple[PlacedRoom, ...],
    *,
    plan_id: UUID,
) -> tuple[list[Room], list[Wall]]:
    """Build M3 rooms and deduplicated shared wall segments covering 100% of room boundaries."""
    x_by_y: dict[float, set[float]] = {}
    y_by_x: dict[float, set[float]] = {}
    for room in rooms:
        x0, y0, x1, y1 = room.bounds
        for y in (y0, y1):
            x_by_y.setdefault(y, set()).update((x0, x1))
        for x in (x0, x1):
            y_by_x.setdefault(x, set()).update((y0, y1))

    walls_by_key: dict[tuple[tuple[float, float], tuple[float, float]], Wall] = {}
    wall_order: list[Wall] = []

    def get_wall(start: tuple[float, float], end: tuple[float, float]) -> UUID:
        p1, p2 = sorted((start, end))
        key = (p1, p2)
        existing = walls_by_key.get(key)
        if existing is not None:
            return existing.id
        wall_id = _det_uuid("wall", plan_id, p1[0], p1[1], p2[0], p2[1])
        wall = Wall(
            id=wall_id,
            start=CoordinatePoint(x=p1[0], y=p1[1]),
            end=CoordinatePoint(x=p2[0], y=p2[1]),
            thickness=DEFAULT_WALL_THICKNESS_M,
        )
        walls_by_key[key] = wall
        wall_order.append(wall)
        return wall_id

    type_counters: Counter[str] = Counter()
    m3_rooms: list[Room] = []
    for room in rooms:
        x0, y0, x1, y1 = room.bounds
        type_counters[room.room_type] += 1
        room_name = f"{room.room_type}-{type_counters[room.room_type]}"

        xs_bottom = sorted(x for x in x_by_y.get(y0, {x0, x1}) if x0 <= x <= x1)
        xs_top = sorted((x for x in x_by_y.get(y1, {x0, x1}) if x0 <= x <= x1), reverse=True)
        ys_right = sorted(y for y in y_by_x.get(x1, {y0, y1}) if y0 <= y <= y1)
        ys_left = sorted((y for y in y_by_x.get(x0, {y0, y1}) if y0 <= y <= y1), reverse=True)

        segment_ids: list[UUID] = []
        for a, b in zip(xs_bottom, xs_bottom[1:]):
            segment_ids.append(get_wall((a, y0), (b, y0)))
        for a, b in zip(ys_right, ys_right[1:]):
            segment_ids.append(get_wall((x1, a), (x1, b)))
        for a, b in zip(xs_top, xs_top[1:]):
            segment_ids.append(get_wall((a, y1), (b, y1)))
        for a, b in zip(ys_left, ys_left[1:]):
            segment_ids.append(get_wall((x0, a), (x0, b)))

        unique_wall_ids = list(dict.fromkeys(segment_ids))
        polygon = [
            CoordinatePoint(x=x0, y=y0),
            CoordinatePoint(x=x1, y=y0),
            CoordinatePoint(x=x1, y=y1),
            CoordinatePoint(x=x0, y=y1),
            CoordinatePoint(x=x0, y=y0),
        ]
        m3_rooms.append(
            Room(
                id=room.slot_id,
                name=room_name,
                type=room.room_type,
                polygon=polygon,
                wallIds=unique_wall_ids,
            )
        )

    return m3_rooms, wall_order


def generate_plans(
    request: GenerationInput,
    *,
    clock: Callable[[], datetime] | None = None,
    limits: SearchLimits | None = None,
) -> GenerationResult:
    """Execute D02 feasibility, D03/D04 placement and diversity, and M3 geometry verification."""
    request = GenerationInput.model_validate(request)
    confirmed_parcel = ConfirmedMetricParcel(
        projectId=request.projectId,
        landRevisionId=request.landRevisionId,
        land=request.land,
    )
    area_assumptions = AreaAssumptions(
        projectId=request.projectId,
        landRevisionId=request.landRevisionId,
        requirementsRevisionId=request.requirementsRevisionId,
        roomProgram=request.roomProgram,
        additionalSpaceAreasM2=[],
        assumptionReference=AREA_ASSUMPTION_REFERENCE,
    )
    reviewed_setbacks = (
        ReviewedSetbackSnapshot(
            projectId=request.projectId,
            landRevisionId=request.landRevisionId,
            requirementsRevisionId=request.requirementsRevisionId,
            synthetic=True,
            regulatoryEvidence=request.regulatoryEvidence,
        )
        if request.regulatoryEvidence.status == "REVIEWED"
        else None
    )

    assessment = assess_feasibility(
        request,
        confirmed_parcel=confirmed_parcel,
        reviewed_setbacks=reviewed_setbacks,
        area_assumptions=area_assumptions,
    )
    if assessment.result.status != "FEASIBLE":
        return _map_feasibility_failure(request, assessment)

    placement_assessment = PlacementAssessment(assessment, request.regulatoryEvidence)
    placement_requirements = PlacementRequirements(
        projectId=request.projectId,
        landRevisionId=request.landRevisionId,
        requirementsRevisionId=request.requirementsRevisionId,
        catalogueVersion=request.roomProgram.catalogueVersion,
        unit="m",
        level=request.roomProgram.level,
        roomCounts=dict(Counter(slot.roomType for slot in request.roomProgram.rooms)),
        slots=[
            SlotPlacementPolicy(
                slotId=slot.slotId,
                requiredAreaM2=slot.dimensions.minWidthM * slot.dimensions.minDepthM,
                allowRotation=True,
            )
            for slot in request.roomProgram.rooms
        ],
        optionalPairs=[],
    )

    generation = d04.generate_alternatives(
        request,
        placement_assessment,
        placement_requirements,
        confirmed_parcel=confirmed_parcel,
        reviewed_setbacks=reviewed_setbacks,
        mandatory_kinds=("setback",),
        physical_access_required=False,
        limits=limits,
    )
    if generation.status != d04.Status.VALID or len(generation.candidates) != 3:
        return _map_d04_failure(request, generation)

    now = (clock or (lambda: datetime.now(timezone.utc)))()
    if now.tzinfo is None or now.utcoffset() is None:
        raise ValueError("clock must return an offset-aware timestamp")
    now = now.astimezone(timezone.utc)

    coord = request.land.coordinateSystem
    m3_coord = CoordinateSystem(
        type=coord.type,
        unit=coord.unit,
        origin=CoordinatePoint(x=coord.origin.x, y=coord.origin.y),
        xDirection=coord.xDirection,
        yDirection=coord.yDirection,
    )

    alternatives: list[GenerationAlternative] = []
    for index, candidate in enumerate(generation.candidates):
        signature_value = candidate.validation.candidate_id
        if not signature_value:
            return _failure_result(request, "FAILED", "GENERATION_FAILED")

        alt_id = _det_uuid(
            "alternative",
            request.projectId,
            request.landRevisionId,
            request.requirementsRevisionId,
            request.seed,
            signature_value,
            index,
        )
        plan_id = _det_uuid(
            "plan",
            request.projectId,
            request.landRevisionId,
            request.requirementsRevisionId,
            request.seed,
            signature_value,
            index,
        )
        floor_id = _det_uuid("floor", plan_id, 0)
        validation_id = _det_uuid("validation", plan_id, signature_value)

        m3_rooms, m3_walls = _split_room_walls(candidate.rooms, plan_id=plan_id)
        plan_geometry = PlanGeometry(
            schemaVersion=DRAFT_SCHEMA_VERSION,
            projectId=request.projectId,
            planId=plan_id,
            landRevisionId=request.landRevisionId,
            requirementsRevisionId=request.requirementsRevisionId,
            coordinateSystem=m3_coord,
            floors=[
                Floor(
                    id=floor_id,
                    level=request.roomProgram.level,
                    rooms=m3_rooms,
                    walls=m3_walls,
                    openings=[],
                )
            ],
        )
        geometry_diagnostics = validate_plan_geometry(plan_geometry)
        if geometry_diagnostics:
            return _failure_result(request, "FAILED", "WALL_TOPOLOGY_INVALID", geometry_diagnostics)

        geometry_hash = sha256(plan_geometry.model_dump_json().encode("utf-8")).hexdigest()
        floor_area_m2 = fsum(
            (room.bounds[2] - room.bounds[0]) * (room.bounds[3] - room.bounds[1])
            for room in candidate.rooms
        )
        validation = ValidationResult(
            projectId=request.projectId,
            landRevisionId=request.landRevisionId,
            requirementsRevisionId=request.requirementsRevisionId,
            validationId=validation_id,
            candidateId=plan_id,
            geometryHash=geometry_hash,
            geometryValid=True,
            requirementsMatch=True,
            regulatoryEvidenceStatus="REVIEWED",
            hasBlockingIssues=False,
            validatorVersion=VALIDATOR_VERSION,
            ruleSetVersion=request.regulatoryEvidence.ruleSetVersion,
            validatedAtUtc=now,
            diagnostics=[],
        )
        alternatives.append(
            GenerationAlternative(
                projectId=request.projectId,
                landRevisionId=request.landRevisionId,
                requirementsRevisionId=request.requirementsRevisionId,
                alternativeId=alt_id,
                geometry=plan_geometry,
                metrics=AlternativeMetrics(
                    floorAreaM2=floor_area_m2,
                    footprintAreaM2=floor_area_m2,
                    roomCount=len(m3_rooms),
                ),
                validation=validation,
                diversitySignature=DiversitySignature(
                    version=DIVERSITY_SIGNATURE_VERSION,
                    value=signature_value,
                ),
                algorithmVersion=ALGORITHM_VERSION,
            )
        )

    return GenerationResult(
        schemaVersion="m6-generation-result/0.1-draft",
        projectId=request.projectId,
        landRevisionId=request.landRevisionId,
        requirementsRevisionId=request.requirementsRevisionId,
        outcome="SUCCESS",
        reasonCode=None,
        algorithmVersion=ALGORITHM_VERSION,
        seed=request.seed,
        alternatives=alternatives,
        diagnostics=[],
    )
