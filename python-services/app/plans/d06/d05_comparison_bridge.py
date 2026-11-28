"""Read-only D05 generation-result to D06 comparison projection.

This adapter is deliberately NOT a selection, evidence-authority, persistence,
or M3 editor handoff adapter. It measures D05 geometry without converting
D05's synthetic validation flag into trusted approval. The two hash algorithms
remain distinct and are exposed by separate names.

Caller must load the D05 result and job from an authenticated authoritative
repository; this pure function cannot establish ownership or data provenance.
"""
from __future__ import annotations

from dataclasses import dataclass
from hashlib import sha256
from math import isclose
import re
from typing import Any

from app.plans.d06.comparison import compare_alternatives
from app.plans.d06.contracts import (
    CandidateGeometry,
    ComparisonMetrics,
    ComparisonRequest,
    JobRef,
    Opening,
    Point2D,
    Polygon2D,
    ProjectRef,
    RevisionRef,
    Room,
    WallSegment,
    build_candidate_geometry,
)


class D05ComparisonBridgeError(ValueError):
    """D05 response cannot safely be projected for read-only comparison."""


@dataclass(frozen=True)
class D05ComparedAlternative:
    alternative_id: str
    candidate_plan_id: str
    d05_geometry_json_sha256: str  # D05's unprefixed SHA-256 of model_dump_json()
    d06_projection_hash: str  # D06's distinct, prefixed, rounded projection hash
    metrics: ComparisonMetrics


@dataclass(frozen=True)
class D05ComparisonProjection:
    job_id: str
    project_id: str
    land_revision_id: str
    requirements_revision_id: str
    alternatives: tuple[D05ComparedAlternative, ...]


def _project_geometry(geometry: Any, candidate_id: str) -> CandidateGeometry:
    if len(geometry.floors) != 1 or geometry.floors[0].level != 0:
        raise D05ComparisonBridgeError("Only one level-0 D05 floor is supported")
    frame = geometry.coordinateSystem
    if (frame.type, frame.unit, frame.xDirection, frame.yDirection) != (
        "localCartesian", "m", "right", "up"
    ):
        raise D05ComparisonBridgeError("Unsupported D05 coordinate frame")

    floor = geometry.floors[0]
    rooms: list[Room] = []
    walls: list[WallSegment] = []
    openings: list[Opening] = []
    for room in floor.rooms:
        ring = room.polygon
        if len(ring) < 4 or ring[0] != ring[-1]:
            raise D05ComparisonBridgeError("D05 room polygon is not a closed ring")
        rooms.append(
            Room(
                room_id=str(room.id),
                room_type=room.type,
                polygon=Polygon2D(
                    tuple(Point2D(float(p.x), float(p.y)) for p in ring[:-1])
                ),
            )
        )
    for wall in floor.walls:
        walls.append(
            WallSegment(
                wall_id=str(wall.id),
                start=Point2D(float(wall.start.x), float(wall.start.y)),
                end=Point2D(float(wall.end.x), float(wall.end.y)),
                thickness=float(wall.thickness),
            )
        )
    for opening in floor.openings:
        openings.append(
            Opening(
                opening_id=str(opening.id),
                wall_id=str(opening.wallId),
                offset=float(opening.offset),
                width=float(opening.width),
                opening_type=opening.type,
            )
        )
    return build_candidate_geometry(candidate_id, tuple(rooms), tuple(walls), tuple(openings))


def compare_d05_generation_result(job: JobRef, result: Any) -> D05ComparisonProjection:
    """Project a successfully completed D05 result into *read-only* metrics.

    Does not return a CandidateGeometry or ValidationEvidence because those
    values MUST NOT be reused for D06 selection or M3 draft persistence.
    """
    if not isinstance(job, JobRef) or not job.is_eligible_for_selection():
        raise D05ComparisonBridgeError("D05 job must be in SUCCEEDED state")
    if result.outcome != "SUCCESS" or len(result.alternatives) != 3:
        raise D05ComparisonBridgeError("D05 comparison requires three successful alternatives")
    project_id = str(result.projectId)
    land_id = str(result.landRevisionId)
    requirements_id = str(result.requirementsRevisionId)
    if job.project_id != project_id:
        raise D05ComparisonBridgeError("D05 job and result project mismatch")

    by_plan: dict[str, CandidateGeometry] = {}
    by_source_id: dict[str, tuple[str, str]] = {}
    for alternative in result.alternatives:
        geom = alternative.geometry
        plan_id = str(geom.planId)
        alt_id = str(alternative.alternativeId)
        binding = (project_id, land_id, requirements_id)
        for item in (alternative, geom, alternative.validation):
            actual = (
                str(item.projectId),
                str(item.landRevisionId),
                str(item.requirementsRevisionId),
            )
            if actual != binding:
                raise D05ComparisonBridgeError("D05 geometry/validation revision mismatch")
        if str(alternative.validation.candidateId) != plan_id:
            raise D05ComparisonBridgeError("D05 validation does not refer to the plan")
        if alternative.validation.hasBlockingIssues:
            raise D05ComparisonBridgeError("D05 alternative reports blocking validation issues")
        if plan_id in by_plan or alt_id in by_source_id:
            raise D05ComparisonBridgeError("Duplicate D05 plan or alternative ID")
        # D05 service specifically hashes the PlanGeometry Pydantic model_dump_json
        # bytes without a sha256: prefix; do NOT substitute the D06 projection hash.
        if not callable(getattr(geom, "model_dump_json", None)):
            raise D05ComparisonBridgeError("D05 geometry serialization is unavailable")
        digest = sha256(geom.model_dump_json().encode("utf-8")).hexdigest()
        if not re.fullmatch(r"[0-9a-f]{64}", alternative.validation.geometryHash) or (
            digest != alternative.validation.geometryHash
        ):
            raise D05ComparisonBridgeError("D05 original geometry hash mismatch")
        try:
            converted = _project_geometry(geom, plan_id)
        except D05ComparisonBridgeError:
            raise
        except (ValueError, TypeError, AttributeError, OverflowError) as exc:
            raise D05ComparisonBridgeError("D05 geometry cannot be projected") from exc
        if alternative.metrics.roomCount != len(converted.rooms):
            raise D05ComparisonBridgeError("D05 reported room count mismatch")
        by_plan[plan_id] = converted
        by_source_id[alt_id] = (plan_id, digest)

    comparison = compare_alternatives(
        ComparisonRequest(
            job_ref=job,
            project_ref=ProjectRef(project_id),
            candidate_ids=list(by_plan),
            revision_ref=RevisionRef(requirements_id, "requirements"),
        ),
        by_plan,
    )
    if comparison.errors or len(comparison.metrics) != 3:
        raise D05ComparisonBridgeError("D05 geometry comparison failed")
    by_metric_id = {metric.candidate_id: metric for metric in comparison.metrics}
    output: list[D05ComparedAlternative] = []
    for alternative in result.alternatives:
        alternative_id = str(alternative.alternativeId)
        plan_id, source_hash = by_source_id[alternative_id]
        measured = by_metric_id[plan_id]
        if not isclose(
            measured.supported_area_m2,
            float(alternative.metrics.floorAreaM2),
            rel_tol=0.0,
            abs_tol=0.0001,
        ):
            raise D05ComparisonBridgeError("D05 reported floor area mismatch")
        output.append(
            D05ComparedAlternative(
                alternative_id=alternative_id,
                candidate_plan_id=plan_id,
                d05_geometry_json_sha256=source_hash,
                d06_projection_hash=measured.geometry_hash,
                metrics=measured,
            )
        )
    return D05ComparisonProjection(
        job_id=job.job_id,
        project_id=project_id,
        land_revision_id=land_id,
        requirements_revision_id=requirements_id,
        alternatives=tuple(output),
    )
