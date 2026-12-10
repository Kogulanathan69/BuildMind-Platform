"""
D06-A: Alternative Comparison  [STANDALONE PROTOTYPE]
======================================================
Derives measurements from actual candidate geometry.
Never fabricates scores, measurements or regulatory compliance.

Fixes applied in audit pass 2026-11-26:
  - Removed unused WrongJobError / WrongProjectError that were promised in
    docstring but never raised (misleading contract).
  - Clarified supported_area vs total_floor_area distinction in returned metrics.
  - Added duplicate room_id detection within geometry (now also caught by
    CandidateGeometry.__post_init__, but kept here for defense-in-depth error msg).
  - Empty candidate_ids list now yields an empty result with no error.

Owner: M6 D06
"""
from __future__ import annotations

from collections import defaultdict
from typing import Mapping

from app.plans.d06.contracts import (
    CandidateGeometry,
    ComparisonMetrics,
    ComparisonRequest,
    ComparisonResult,
    RoomSummary,
    compute_geometry_hash,
)


class ComparisonError(Exception):
    pass


class DuplicateAlternativeError(ComparisonError):
    pass


class MalformedGeometryError(ComparisonError):
    pass


def _derive_metrics(geometry: CandidateGeometry) -> ComparisonMetrics:
    """
    Derive measurements exclusively from actual geometry.

    supported_area_m2: sum of all room polygon areas (net usable area).
    total_floor_area_m2: set equal to supported_area_m2 in this prototype
        because gross floor area requires authoritative wall-volume data
        not yet available. Labelled explicitly in ComparisonMetrics docstring.
    """
    # Recompute hash to verify geometry integrity before reading any measurements
    expected_hash = compute_geometry_hash(geometry)
    if expected_hash != geometry.geometry_hash:
        raise MalformedGeometryError(
            f"Geometry hash mismatch for candidate {geometry.candidate_id!r}: "
            f"stored={geometry.geometry_hash!r} recomputed={expected_hash!r}"
        )

    room_type_areas: dict[str, float] = defaultdict(float)
    room_type_counts: dict[str, int] = defaultdict(int)
    supported_area = 0.0

    seen_room_ids: set[str] = set()
    for room in geometry.rooms:
        # Defense-in-depth: CandidateGeometry.__post_init__ already enforces this,
        # but surface a clear error here if somehow bypassed.
        if room.room_id in seen_room_ids:
            raise MalformedGeometryError(
                f"Duplicate room_id {room.room_id!r} in candidate "
                f"{geometry.candidate_id!r}; geometry is inconsistent"
            )
        seen_room_ids.add(room.room_id)

        area = room.area()
        if area <= 0:
            raise MalformedGeometryError(
                f"Room {room.room_id!r} in candidate {geometry.candidate_id!r} "
                f"has non-positive area {area}"
            )
        supported_area += area
        room_type_areas[room.room_type] += area
        room_type_counts[room.room_type] += 1

    room_breakdown = tuple(
        RoomSummary(
            room_type=rtype,
            count=room_type_counts[rtype],
            total_area_m2=round(room_type_areas[rtype], 4),
        )
        for rtype in sorted(room_type_areas)
    )

    return ComparisonMetrics(
        candidate_id=geometry.candidate_id,
        supported_area_m2=round(supported_area, 4),
        # Prototype: equals supported_area until gross-area deduction is available.
        total_floor_area_m2=round(supported_area, 4),
        # Generated circulation (hallways) is not a customer room; it stays in the area breakdown.
        room_count=sum(1 for room in geometry.rooms if room.room_type not in ("hallway", "foyer", "circulation")),
        room_breakdown=room_breakdown,
        wall_count=len(geometry.walls),
        opening_count=len(geometry.openings),
        geometry_hash=geometry.geometry_hash,
    )


def compare_alternatives(
    request: ComparisonRequest,
    geometry_by_candidate: Mapping[str, CandidateGeometry],
) -> ComparisonResult:
    """
    Compute comparison metrics for all requested candidates.

    Parameters
    ----------
    request:
        Validated comparison request (job, project, candidate IDs, revision).
    geometry_by_candidate:
        Map from candidate_id → CandidateGeometry, provided by caller.
        Caller must source geometry from authoritative store; D06 never fabricates.

    Returns
    -------
    ComparisonResult with per-candidate metrics and per-candidate error strings.
    Errors are non-fatal per candidate; the result is still returned.

    Raises
    ------
    DuplicateAlternativeError   if request.candidate_ids contains duplicates.
    ComparisonError             if the candidate list exceeds 20 items.
    """
    # Validate candidate ID uniqueness in request
    seen: set[str] = set()
    for cid in request.candidate_ids:
        if cid in seen:
            raise DuplicateAlternativeError(
                f"Duplicate candidate_id in comparison request: {cid!r}"
            )
        seen.add(cid)

    if len(request.candidate_ids) > 20:
        raise ComparisonError("Comparison request exceeds maximum of 20 candidates")

    metrics: list[ComparisonMetrics] = []
    errors: list[str] = []

    for cid in request.candidate_ids:
        if cid not in geometry_by_candidate:
            errors.append(f"Geometry missing for candidate {cid!r}")
            continue

        geometry = geometry_by_candidate[cid]

        # Verify identity binding: stored geometry must be for the requested candidate
        if geometry.candidate_id != cid:
            errors.append(
                f"Geometry candidate_id mismatch: requested {cid!r}, "
                f"got {geometry.candidate_id!r}"
            )
            continue

        try:
            m = _derive_metrics(geometry)
            metrics.append(m)
        except MalformedGeometryError as exc:
            errors.append(str(exc))
        except Exception as exc:  # noqa: BLE001
            errors.append(f"Unexpected error processing candidate {cid!r}: {exc}")

    return ComparisonResult(
        job_id=request.job_ref.job_id,
        project_id=request.project_ref.project_id,
        revision_id=request.revision_ref.revision_id,
        metrics=metrics,
        errors=errors,
    )
