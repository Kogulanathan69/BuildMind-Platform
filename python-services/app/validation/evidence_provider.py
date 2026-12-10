"""M6-owned validation evidence computation over server-resolved snapshots."""

from dataclasses import dataclass
from datetime import datetime, timezone
from typing import Callable
from uuid import UUID, uuid4

from pydantic import Field

from app.geometry.containment import MetricGeometryInput, assess_building_containment
from app.geometry.exterior_footprint import build_explicit_footprint
from app.geometry.land_integrity import prepare_verified_land_geometry
from app.geometry.footprint.contracts import Diagnostic, ResponseModel
from app.plan_editor.schemas.geometry import PlanGeometry
from app.validation.boundary import ContractJsonError, parse_contract_json
from app.validation.contracts import GeometrySha256, ValidationResult
from app.validation.geometry_checks import validate_plan_geometry
from app.validation.geometry_hash import is_geometry_hash, matches_geometry_hash

VALIDATOR_VERSION = "m6-plan-geometry/1"
PROVENANCE = "SERVER_RESOLVED_EXACT_UTF8_GEOMETRY"


@dataclass(frozen=True)
class TrustedValidationDependencies:
    requirements_match: bool
    regulatory_evidence_status: str
    rule_set_version: str | None


@dataclass(frozen=True)
class ResolvedConfirmedLand:
    project_id: UUID
    revision_id: UUID
    coordinate_frame_id: str
    geometry_hash: str
    geometry_bytes: bytes
    confirmed: bool
    max_payload_bytes: int = 1_048_576


@dataclass(frozen=True)
class ResolvedCandidateSnapshot:
    project_id: UUID
    plan_id: UUID
    candidate_id: UUID
    land_revision_id: UUID
    requirements_revision_id: UUID
    geometry_json: str
    geometry_hash: str
    coordinate_frame_id: str
    confirmed_land: ResolvedConfirmedLand | None
    dependencies: TrustedValidationDependencies
    occupied_room_geometries: tuple[MetricGeometryInput, ...] | None = None
    occupied_wall_geometries: tuple[MetricGeometryInput, ...] | None = None


class TrustedValidationEvidence(ValidationResult):
    # The trusted M3 integration contract protects the exact C# UTF-8 hash
    # representation.  The older provisional generation DTO retains its
    # unprefixed digest shape until that shared contract is separately revised.
    geometryHash: GeometrySha256
    planId: UUID
    coordinateFrameId: str
    confirmedLandGeometryHash: GeometrySha256 | None
    validationIssueCodes: list[str] = Field(max_length=1_000)
    provenance: str
    freshnessPolicyVersion: str | None = None
    freshUntilUtc: datetime | None = None


def _critical(code: str, message: str) -> Diagnostic:
    return Diagnostic(
        code=code, severity="CRITICAL", message=message, path=None,
        relatedEntityIds=[], sourceReferenceIds=[],
    )


def compute_validation_evidence(
    snapshot: ResolvedCandidateSnapshot,
    *,
    clock: Callable[[], datetime] | None = None,
    id_factory: Callable[[], UUID] = uuid4,
) -> TrustedValidationEvidence:
    """Compute evidence without inferring unavailable authority or freshness."""

    diagnostics: list[Diagnostic] = []
    geometry: PlanGeometry | None = None
    if not is_geometry_hash(snapshot.geometry_hash) or not matches_geometry_hash(
        snapshot.geometry_json, snapshot.geometry_hash
    ):
        diagnostics.append(_critical("GEOMETRY_HASH_MISMATCH", "The exact geometry hash does not match the resolved snapshot."))
    else:
        try:
            geometry = parse_contract_json(PlanGeometry, snapshot.geometry_json)
        except (ContractJsonError, ValueError):
            diagnostics.append(_critical("GEOMETRY_CONTRACT_INVALID", "The resolved geometry violates the supported contract."))

    geometry_diagnostics: list[Diagnostic] = []
    containment_established = False
    candidate_bindings_match = False
    if geometry is not None:
        if (
            geometry.projectId != snapshot.project_id
            or geometry.planId != snapshot.plan_id
            or geometry.landRevisionId != snapshot.land_revision_id
            or geometry.requirementsRevisionId != snapshot.requirements_revision_id
        ):
            diagnostics.append(_critical("GEOMETRY_BINDING_MISMATCH", "The resolved geometry has inconsistent revision bindings."))
        else:
            candidate_bindings_match = True
            geometry_diagnostics = validate_plan_geometry(geometry)
            diagnostics.extend(geometry_diagnostics)

    land = snapshot.confirmed_land
    prepared_land = None
    if geometry is not None and not candidate_bindings_match:
        # Never prepare or use land/footprint geometry for a mismatched candidate.
        pass
    elif land is None:
        diagnostic = _critical(
            "CONFIRMED_LAND_EVIDENCE_UNAVAILABLE", "Confirmed land geometry is unavailable."
        )
        geometry_diagnostics.append(diagnostic)
        diagnostics.append(diagnostic)
    elif (
        land.project_id != snapshot.project_id
        or land.revision_id != snapshot.land_revision_id
        or land.coordinate_frame_id != snapshot.coordinate_frame_id
        or not is_geometry_hash(land.geometry_hash)
        or not snapshot.coordinate_frame_id
    ):
        diagnostic = _critical(
            "CONFIRMED_LAND_BINDING_MISMATCH", "Confirmed land evidence has inconsistent bindings."
        )
        geometry_diagnostics.append(diagnostic)
        diagnostics.append(diagnostic)
    elif land.confirmed is not True:
        diagnostic = _critical(
            "CONFIRMED_LAND_EVIDENCE_UNAVAILABLE", "The land revision is not explicitly confirmed."
        )
        geometry_diagnostics.append(diagnostic)
        diagnostics.append(diagnostic)
    elif geometry is not None and not geometry_diagnostics:
        prepared = prepare_verified_land_geometry(
            land.geometry_bytes,
            land.geometry_hash,
            max_payload_bytes=land.max_payload_bytes,
            expected_project_id=snapshot.project_id,
            expected_land_revision_id=snapshot.land_revision_id,
            expected_coordinate_frame_id=snapshot.coordinate_frame_id,
        )
        if not prepared.prepared:
            diagnostic = _critical(prepared.code, "Confirmed land geometry could not be prepared safely.")
            geometry_diagnostics.append(diagnostic)
            diagnostics.append(diagnostic)
        else:
            prepared_land = prepared.land

    if prepared_land is not None and geometry is not None and not geometry_diagnostics:
        rooms = snapshot.occupied_room_geometries
        walls = snapshot.occupied_wall_geometries
        if rooms is None:
            diagnostic = _critical(
                "EXPLICIT_ROOM_FOOTPRINT_UNAVAILABLE", "Explicit occupied room geometry is unavailable."
            )
            geometry_diagnostics.append(diagnostic)
            diagnostics.append(diagnostic)
        elif walls is None or not walls:
            diagnostic = _critical(
                "EXPLICIT_WALL_FOOTPRINT_UNAVAILABLE", "Explicit occupied wall geometry is unavailable."
            )
            geometry_diagnostics.append(diagnostic)
            diagnostics.append(diagnostic)
        else:
            footprint = build_explicit_footprint(
                rooms,
                walls,
                expected_frame_id=snapshot.coordinate_frame_id,
                max_components=30_000,
            )
            if not footprint.computed:
                diagnostic = _critical(footprint.code, "The explicit building footprint could not be prepared.")
                geometry_diagnostics.append(diagnostic)
                diagnostics.append(diagnostic)
            else:
                try:
                    containment = assess_building_containment(
                        MetricGeometryInput(prepared_land.coordinate_frame_id, prepared_land.parcel_geometry),
                        footprint.footprint,
                        authoritative_land_evidence=land.confirmed,
                    )
                    containment_established = containment.contained
                    if not containment.contained:
                        diagnostic = _critical(containment.code, "Building containment could not be established.")
                        geometry_diagnostics.append(diagnostic)
                        diagnostics.append(diagnostic)
                except (ImportError, ArithmeticError, TypeError, ValueError, OverflowError):
                    diagnostic = _critical(
                        "CONTAINMENT_CHECK_INCONCLUSIVE", "Building containment could not be evaluated safely."
                    )
                    geometry_diagnostics.append(diagnostic)
                    diagnostics.append(diagnostic)

    dependencies = snapshot.dependencies
    if dependencies.requirements_match is not True:
        diagnostics.append(_critical("REQUIREMENTS_NOT_SATISFIED", "The authoritative requirements check did not pass."))
    if dependencies.regulatory_evidence_status != "REVIEWED":
        diagnostics.append(_critical("REGULATORY_EVIDENCE_INCOMPLETE", "Reviewed regulatory evidence is unavailable."))

    now = (clock or (lambda: datetime.now(timezone.utc)))()
    if now.tzinfo is None or now.utcoffset() is None:
        raise ValueError("clock must return an offset-aware timestamp")
    now = now.astimezone(timezone.utc)
    geometry_valid = geometry is not None and containment_established and not geometry_diagnostics and not any(
        item.code in {"GEOMETRY_HASH_MISMATCH", "GEOMETRY_CONTRACT_INVALID", "GEOMETRY_BINDING_MISMATCH"}
        for item in diagnostics
    )
    issue_codes = list(dict.fromkeys(item.code for item in diagnostics))
    return TrustedValidationEvidence(
        projectId=snapshot.project_id,
        planId=snapshot.plan_id,
        coordinateFrameId=snapshot.coordinate_frame_id,
        confirmedLandGeometryHash=(
            land.geometry_hash if prepared_land is not None
            else None
        ),
        landRevisionId=snapshot.land_revision_id,
        requirementsRevisionId=snapshot.requirements_revision_id,
        validationId=id_factory(),
        candidateId=snapshot.candidate_id,
        geometryHash=snapshot.geometry_hash,
        geometryValid=geometry_valid,
        requirementsMatch=dependencies.requirements_match,
        regulatoryEvidenceStatus=dependencies.regulatory_evidence_status,
        hasBlockingIssues=bool(diagnostics),
        validatorVersion=VALIDATOR_VERSION,
        ruleSetVersion=dependencies.rule_set_version,
        validatedAtUtc=now,
        diagnostics=diagnostics,
        validationIssueCodes=issue_codes,
        provenance=PROVENANCE,
        freshnessPolicyVersion=None,
        freshUntilUtc=None,
    )
