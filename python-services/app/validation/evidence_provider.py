"""Isolated M6 evidence computation from a trusted candidate snapshot."""

from dataclasses import dataclass
from datetime import datetime, timezone
from hashlib import sha256
from itertools import combinations
from typing import Callable, Literal
from uuid import UUID, uuid4

from pydantic import Field, ValidationError
from shapely.geometry import LineString, Polygon

from app.geometry.footprint.contracts import Diagnostic, NonNilUUID, RevisionBinding, Text
from app.geometry.footprint.parcel import (
    MAX_COORDINATE_M, MAX_EXTERIOR_EDGES, MIN_AREA_M2, MIN_CLEARANCE_M,
    ConfirmedMetricParcel, ParcelError, validate_confirmed_parcel,
)
from app.plan_editor.operations.engine import EditOperationError, validate_candidate_structure
from app.plan_editor.schemas.geometry import DRAFT_SCHEMA_VERSION, PlanGeometry

from .boundary import ContractJsonError, parse_contract_json
from .contracts import Sha256, UtcTimestamp, ValidationResult

REQUEST_VERSION = "m6-validation-request/0.1-isolated"
RESULT_VERSION = "m6-validation-result/0.1-isolated"
VALIDATOR_VERSION = "m6-parcel-plan-geometry/0.1-isolated"


class ValidationRequest(RevisionBinding):
    schemaVersion: Literal["m6-validation-request/0.1-isolated"]
    planId: NonNilUUID
    candidateId: NonNilUUID
    frameId: NonNilUUID
    sourceCrs: Text
    calculationCrs: Text
    geometryJson: str = Field(min_length=2)
    geometryHash: Sha256


class ValidationResponse(ValidationResult):
    schemaVersion: Literal["m6-validation-result/0.1-isolated"]
    planId: NonNilUUID
    frameId: NonNilUUID
    sourceCrs: Text
    calculationCrs: Text
    frameProvenance: Text
    expiresAtUtc: UtcTimestamp


@dataclass(frozen=True)
class CandidateSnapshot:
    """Server-owned snapshot. Resolver must authorize scope and read it atomically."""

    parcel: ConfirmedMetricParcel
    plan_id: UUID
    candidate_id: UUID
    requirements_revision_id: UUID
    frame_id: UUID
    source_crs: str
    calculation_crs: str
    frame_provenance: str
    geometry_bytes: bytes
    exterior_edges: tuple[tuple[UUID, tuple[float, float], tuple[float, float]], ...]
    expires_at: datetime


SnapshotSource = Callable[[UUID, UUID, UUID], CandidateSnapshot | None]


class ProviderUnavailable(Exception):
    """Trusted snapshot or dependency could not be resolved safely."""


class EvidenceRejected(Exception):
    def __init__(self, status: int, code: str):
        self.status = status
        self.code = code


def _segment(start, end):
    return frozenset((start, end))


def _xy(point):
    return point.x, point.y


def _check_geometry(geometry: PlanGeometry, parcel_polygon) -> tuple[bool | None, str | None]:
    if len(geometry.floors) != 1 or geometry.floors[0].level != 0:
        return None, "GEOMETRY_SCOPE_UNSUPPORTED"
    floor = geometry.floors[0]
    if not floor.rooms:
        return None, "GEOMETRY_SCOPE_UNSUPPORTED"
    try:
        validate_candidate_structure(geometry)
    except EditOperationError:
        return False, "CANDIDATE_STRUCTURE_INVALID"

    polygons = []
    for room in floor.rooms:
        if len(room.polygon) - 1 > MAX_EXTERIOR_EDGES:
            return None, "GEOMETRY_SCOPE_UNSUPPORTED"
        vertices = [_xy(point) for point in room.polygon]
        if any(max(abs(x), abs(y)) > MAX_COORDINATE_M for x, y in vertices):
            return None, "GEOMETRY_SCOPE_UNSUPPORTED"
        polygon = Polygon(vertices)
        if (
            len(set(vertices[:-1])) != len(vertices) - 1 or not polygon.is_valid
            or polygon.area < MIN_AREA_M2 or polygon.minimum_clearance < MIN_CLEARANCE_M
        ):
            return False, "ROOM_POLYGON_INVALID"
        if not parcel_polygon.covers(polygon):
            return False, "GEOMETRY_OUTSIDE_PARCEL"
        polygons.append(polygon)
    for wall in floor.walls:
        if not parcel_polygon.covers(LineString([_xy(wall.start), _xy(wall.end)])):
            return False, "GEOMETRY_OUTSIDE_PARCEL"
    if any(left.relate_pattern(right, "T********") for left, right in combinations(polygons, 2)):
        return False, "ROOM_INTERIORS_OVERLAP"
    return True, None


def validate_snapshot(request: ValidationRequest, resolve: SnapshotSource) -> ValidationResponse:
    snapshot = resolve(request.projectId, request.planId, request.candidateId)
    if snapshot is None or (
        snapshot.parcel.projectId, snapshot.plan_id, snapshot.candidate_id
    ) != (request.projectId, request.planId, request.candidateId):
        raise EvidenceRejected(404, "CANDIDATE_NOT_FOUND")
    if snapshot.expires_at.utcoffset() is None:
        raise ProviderUnavailable()
    if utc_now() >= snapshot.expires_at:
        raise EvidenceRejected(409, "VALIDATION_SNAPSHOT_EXPIRED")
    if snapshot.parcel.landRevisionId != request.landRevisionId:
        raise EvidenceRejected(409, "LAND_REVISION_STALE")
    if snapshot.requirements_revision_id != request.requirementsRevisionId:
        raise EvidenceRejected(409, "REQUIREMENTS_REVISION_STALE")
    if not snapshot.frame_provenance.strip():
        raise ProviderUnavailable()
    if (snapshot.frame_id, snapshot.source_crs, snapshot.calculation_crs) != (
        request.frameId, request.sourceCrs, request.calculationCrs,
    ):
        raise EvidenceRejected(409, "COORDINATE_FRAME_MISMATCH")

    try:
        submitted = request.geometryJson.encode("utf-8")
    except UnicodeError:
        raise EvidenceRejected(422, "GEOMETRY_SCHEMA_INVALID") from None
    actual_hash = sha256(submitted).hexdigest()
    if request.geometryHash != actual_hash:
        raise EvidenceRejected(409, "GEOMETRY_HASH_MISMATCH")
    if submitted != snapshot.geometry_bytes:
        raise EvidenceRejected(409, "CANDIDATE_GEOMETRY_CHANGED")
    try:
        geometry = parse_contract_json(PlanGeometry, submitted)
    except (ContractJsonError, ValidationError):
        raise EvidenceRejected(422, "GEOMETRY_SCHEMA_INVALID") from None
    if (
        geometry.projectId, geometry.planId, geometry.landRevisionId, geometry.requirementsRevisionId
    ) != (request.projectId, request.planId, request.landRevisionId, request.requirementsRevisionId):
        raise EvidenceRejected(409, "GEOMETRY_BINDING_MISMATCH")

    expected_frame = snapshot.parcel.land.coordinateSystem
    if geometry.coordinateSystem.model_dump() != expected_frame.model_dump():
        raise EvidenceRejected(409, "COORDINATE_FRAME_MISMATCH")
    try:
        parcel = validate_confirmed_parcel(snapshot.parcel, request.projectId, request.landRevisionId)
    except (ParcelError, ValidationError):
        raise ProviderUnavailable() from None
    segments = {_segment(*edge.coords) for edge in parcel.edges}
    ids = [edge_id for edge_id, _, _ in snapshot.exterior_edges]
    mapped = {_segment(start, end) for _, start, end in snapshot.exterior_edges}
    if (
        len(ids) != len(segments) or len(set(ids)) != len(ids)
        or any(not edge_id.int for edge_id in ids) or mapped != segments
    ):
        raise EvidenceRejected(503, "EDGE_ASSOCIATION_UNAVAILABLE")

    valid, issue = _check_geometry(geometry, parcel.polygon)
    now = utc_now()
    if now >= snapshot.expires_at:
        raise EvidenceRejected(409, "VALIDATION_SNAPSHOT_EXPIRED")
    diagnostics = [
        Diagnostic(code="REQUIREMENTS_UNCHECKED", severity="CRITICAL", message="Authoritative requirements were not checked."),
        Diagnostic(code="REGULATORY_EVIDENCE_MISSING", severity="CRITICAL", message="Reviewed regulatory evidence is unavailable."),
    ]
    if issue:
        diagnostics.insert(0, Diagnostic(code=issue, severity="CRITICAL", message="Geometry did not pass the isolated checks."))
    return ValidationResponse(
        schemaVersion=RESULT_VERSION, validatorVersion=VALIDATOR_VERSION,
        validationId=uuid4(), candidateId=snapshot.candidate_id, planId=snapshot.plan_id,
        geometryHash=actual_hash, projectId=snapshot.parcel.projectId,
        landRevisionId=snapshot.parcel.landRevisionId,
        requirementsRevisionId=snapshot.requirements_revision_id,
        frameId=snapshot.frame_id, sourceCrs=snapshot.source_crs, calculationCrs=snapshot.calculation_crs,
        frameProvenance=snapshot.frame_provenance, validatedAtUtc=now, expiresAtUtc=snapshot.expires_at,
        geometryValid=valid, requirementsMatch=None, regulatoryEvidenceStatus="MISSING",
        hasBlockingIssues=True, ruleSetVersion=None, diagnostics=diagnostics,
    )


def utc_now() -> datetime:
    return datetime.now(timezone.utc)
