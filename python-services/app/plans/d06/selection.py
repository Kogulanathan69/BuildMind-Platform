"""
D06-B: Alternative Selection
==============================
Owner-scoped selection with explicit trust verification.
Never trusts client-provided owner IDs, readiness flags or validation pass claims.

Owner: M6 D06
"""
from __future__ import annotations

import uuid
from typing import Optional

from app.plans.d06.contracts import (
    ActorContext,
    CandidateGeometry,
    JobRef,
    ProjectRef,
    RevisionRef,
    SelectedAlternativeRef,
    SelectionRequest,
    ValidationEvidence,
    compute_geometry_hash,
)


class SelectionError(Exception):
    pass


class UnauthorizedSelectionError(SelectionError):
    pass


class StaleRevisionError(SelectionError):
    pass


class GeometryMismatchError(SelectionError):
    pass


class InvalidJobStateError(SelectionError):
    pass


class UntrustedEvidenceError(SelectionError):
    pass


class AlternativeNotInJobError(SelectionError):
    pass


def _verify_actor(actor: ActorContext) -> None:
    """Reject any actor that is not server-verified."""
    if not actor.is_verified:
        raise UnauthorizedSelectionError(
            "Selection rejected: actor context is not server-verified"
        )
    if not actor.owner_id:
        raise UnauthorizedSelectionError(
            "Selection rejected: owner_id is empty"
        )


def _verify_job_eligible(job_ref: JobRef) -> None:
    if not job_ref.is_eligible_for_selection():
        raise InvalidJobStateError(
            f"Job {job_ref.job_id!r} is not in SUCCEEDED state "
            f"(current: {job_ref.state!r}); selection rejected"
        )


def _verify_project_match(request: SelectionRequest) -> None:
    if request.job_ref.project_id != request.project_ref.project_id:
        raise SelectionError(
            f"Job project_id {request.job_ref.project_id!r} does not match "
            f"request project_id {request.project_ref.project_id!r}"
        )


def _verify_candidate_in_job(
    candidate_id: str,
    job_ref: JobRef,
    job_candidate_ids: frozenset[str],
) -> None:
    """Verify the candidate belongs to the stated job."""
    if candidate_id not in job_candidate_ids:
        raise AlternativeNotInJobError(
            f"Candidate {candidate_id!r} does not belong to job {job_ref.job_id!r}"
        )


def _verify_geometry_hash(
    request: SelectionRequest,
    geometry: CandidateGeometry,
) -> None:
    """Recompute hash and verify it matches both request and stored geometry."""
    computed = compute_geometry_hash(geometry)
    if computed != geometry.geometry_hash:
        raise GeometryMismatchError(
            f"Stored geometry hash is inconsistent for candidate "
            f"{geometry.candidate_id!r}: computed={computed!r}, "
            f"stored={geometry.geometry_hash!r}"
        )
    if request.geometry_hash != geometry.geometry_hash:
        raise GeometryMismatchError(
            f"Request geometry_hash {request.geometry_hash!r} does not match "
            f"stored hash {geometry.geometry_hash!r} for candidate "
            f"{request.candidate_id!r}"
        )


def _verify_evidence(
    evidence: ValidationEvidence,
    candidate_id: str,
    geometry_hash: str,
    current_land_revision: RevisionRef,
    current_requirements_revision: RevisionRef,
) -> None:
    """
    Verify evidence is:
    - from trusted authority
    - for the exact candidate
    - for the exact geometry hash
    - indicates passing
    Never accept client-supplied pass claims.
    """
    if not evidence.is_trusted:
        raise UntrustedEvidenceError(
            f"Evidence {evidence.evidence_id!r} is not from a trusted authority"
        )
    if not evidence.passed:
        raise UntrustedEvidenceError(
            f"Evidence {evidence.evidence_id!r} indicates validation did NOT pass; "
            f"selection rejected"
        )
    if evidence.candidate_id != candidate_id:
        raise UntrustedEvidenceError(
            f"Evidence candidate_id {evidence.candidate_id!r} does not match "
            f"selected candidate {candidate_id!r}"
        )
    if evidence.geometry_hash != geometry_hash:
        raise UntrustedEvidenceError(
            f"Evidence geometry_hash {evidence.geometry_hash!r} does not match "
            f"current geometry hash {geometry_hash!r}; evidence is stale"
        )


def select_alternative(
    request: SelectionRequest,
    geometry: CandidateGeometry,
    job_candidate_ids: frozenset[str],
    current_land_revision: RevisionRef,
    current_requirements_revision: RevisionRef,
) -> SelectedAlternativeRef:
    """
    Validate and confirm alternative selection.

    All verification steps are executed unconditionally and in order.
    Any failure raises a specific SelectionError subclass.

    Parameters
    ----------
    request:
        Fully-populated selection request.
    geometry:
        Authoritative geometry retrieved from store for the candidate.
    job_candidate_ids:
        Set of candidate IDs that belong to the stated job (from authoritative store).
    current_land_revision:
        Current authoritative land revision (from M2 authority, not client).
    current_requirements_revision:
        Current authoritative requirements revision (from M5 authority, not client).

    Returns
    -------
    SelectedAlternativeRef with all identity and revision bindings preserved.

    Raises
    ------
    UnauthorizedSelectionError, InvalidJobStateError, AlternativeNotInJobError,
    GeometryMismatchError, StaleRevisionError, UntrustedEvidenceError,
    SelectionError.
    """
    # 1. Trusted actor
    _verify_actor(request.actor)

    # 2. Project identity
    _verify_project_match(request)

    # 3. Job eligible state
    _verify_job_eligible(request.job_ref)

    # 4. Candidate belongs to job
    _verify_candidate_in_job(request.candidate_id, request.job_ref, job_candidate_ids)

    # Geometry identity must match the selected candidate, even if two
    # candidates happen to have identical geometry and therefore the same hash.
    if geometry.candidate_id != request.candidate_id:
        raise GeometryMismatchError(
            f"Geometry candidate_id {geometry.candidate_id!r} does not match "
            f"selected candidate {request.candidate_id!r}"
        )

    # 5. Land revision not stale
    if request.land_revision.revision_id != current_land_revision.revision_id:
        raise StaleRevisionError(
            f"Land revision {request.land_revision.revision_id!r} is stale; "
            f"current is {current_land_revision.revision_id!r}"
        )

    # 6. Requirements revision not stale
    if request.requirements_revision.revision_id != current_requirements_revision.revision_id:
        raise StaleRevisionError(
            f"Requirements revision {request.requirements_revision.revision_id!r} is stale; "
            f"current is {current_requirements_revision.revision_id!r}"
        )

    # 7. Geometry hash verified
    _verify_geometry_hash(request, geometry)

    # 8. Validation evidence trusted and matching
    _verify_evidence(
        request.validation_evidence,
        request.candidate_id,
        request.geometry_hash,
        current_land_revision,
        current_requirements_revision,
    )

    # All checks passed — produce immutable selection record
    return SelectedAlternativeRef(
        selection_id=str(uuid.uuid4()),
        candidate_id=request.candidate_id,
        job_id=request.job_ref.job_id,
        project_id=request.project_ref.project_id,
        owner_id=request.actor.owner_id,  # from verified server context only
        land_revision_id=request.land_revision.revision_id,
        requirements_revision_id=request.requirements_revision.revision_id,
        geometry_hash=request.geometry_hash,
        evidence_id=request.validation_evidence.evidence_id,
    )
