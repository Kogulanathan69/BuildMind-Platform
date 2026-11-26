"""M6-owned validation evidence computation over server-resolved snapshots."""

from dataclasses import dataclass
from datetime import datetime, timezone
from typing import Callable
from uuid import UUID, uuid4

from pydantic import Field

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
class ResolvedCandidateSnapshot:
    project_id: UUID
    plan_id: UUID
    candidate_id: UUID
    land_revision_id: UUID
    requirements_revision_id: UUID
    geometry_json: str
    geometry_hash: str
    dependencies: TrustedValidationDependencies


class TrustedValidationEvidence(ValidationResult):
    # The trusted M3 integration contract protects the exact C# UTF-8 hash
    # representation.  The older provisional generation DTO retains its
    # unprefixed digest shape until that shared contract is separately revised.
    geometryHash: GeometrySha256
    planId: UUID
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
    if geometry is not None:
        if (
            geometry.projectId != snapshot.project_id
            or geometry.planId != snapshot.plan_id
            or geometry.landRevisionId != snapshot.land_revision_id
            or geometry.requirementsRevisionId != snapshot.requirements_revision_id
        ):
            diagnostics.append(_critical("GEOMETRY_BINDING_MISMATCH", "The resolved geometry has inconsistent revision bindings."))
        else:
            geometry_diagnostics = validate_plan_geometry(geometry)
            diagnostics.extend(geometry_diagnostics)

    dependencies = snapshot.dependencies
    if dependencies.requirements_match is not True:
        diagnostics.append(_critical("REQUIREMENTS_NOT_SATISFIED", "The authoritative requirements check did not pass."))
    if dependencies.regulatory_evidence_status != "REVIEWED":
        diagnostics.append(_critical("REGULATORY_EVIDENCE_INCOMPLETE", "Reviewed regulatory evidence is unavailable."))

    now = (clock or (lambda: datetime.now(timezone.utc)))()
    if now.tzinfo is None or now.utcoffset() is None:
        raise ValueError("clock must return an offset-aware timestamp")
    now = now.astimezone(timezone.utc)
    geometry_valid = geometry is not None and not geometry_diagnostics and not any(
        item.code in {"GEOMETRY_HASH_MISMATCH", "GEOMETRY_CONTRACT_INVALID", "GEOMETRY_BINDING_MISMATCH"}
        for item in diagnostics
    )
    issue_codes = list(dict.fromkeys(item.code for item in diagnostics))
    return TrustedValidationEvidence(
        projectId=snapshot.project_id,
        planId=snapshot.plan_id,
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
