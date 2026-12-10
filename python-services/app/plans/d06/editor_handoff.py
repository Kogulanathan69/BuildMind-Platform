"""
D06-C: M3 Editor Handoff
=========================
Provides exact selected alternative reference and corresponding geometry for
the existing M3 draft creation boundary.

Does NOT implement:
  - Plan saving (M3-owned)
  - Plan versioning (M3-owned)
  - Candidate Apply/Reject (M3-owned)
  - Final confirmation (M3-owned)
  - M3-owned transformation logic

If the approved handoff interface is missing this module documents the blocker.

Owner: M6 D06
"""
from __future__ import annotations

from app.plans.d06.contracts import (
    CandidateGeometry,
    M3HandoffPackage,
    SelectedAlternativeRef,
    compute_geometry_hash,
)


class HandoffError(Exception):
    pass


class HandoffGeometryMismatchError(HandoffError):
    pass


class HandoffMissingInterfaceError(HandoffError):
    """
    INTEGRATION BLOCKER: Raised when M3's draft creation boundary interface
    is not available.

    Resolution required from: M3 owner
    Expected interface: M3DraftCreationBoundary.accept_handoff(M3HandoffPackage) -> M3DraftRef
    Missing source: src/BuildMind.Application/Features/Editor/Contracts/IM3DraftCreationBoundary.cs
                    (or equivalent Python adapter)
    """


def prepare_m3_handoff(
    selected_ref: SelectedAlternativeRef,
    geometry: CandidateGeometry,
) -> M3HandoffPackage:
    """
    Assemble the M3 handoff package from a confirmed selection.

    Verifies that the geometry hash in the selected reference matches the
    actual geometry being handed off.  Preserves all identity and revision
    bindings without modification.

    Parameters
    ----------
    selected_ref:
        Immutable selection record from select_alternative().
    geometry:
        Exact geometry at selection time, retrieved from authoritative store.

    Returns
    -------
    M3HandoffPackage ready for delivery to M3 draft creation boundary.

    Raises
    ------
    HandoffGeometryMismatchError
        If the geometry hash in selected_ref does not match the provided geometry.
    """
    # Verify geometry still matches the selection
    actual_hash = compute_geometry_hash(geometry)
    if actual_hash != geometry.geometry_hash:
        raise HandoffGeometryMismatchError(
            f"Geometry is internally inconsistent for candidate "
            f"{geometry.candidate_id!r}: recomputed={actual_hash!r}, "
            f"stored={geometry.geometry_hash!r}"
        )
    if selected_ref.geometry_hash != geometry.geometry_hash:
        raise HandoffGeometryMismatchError(
            f"Selection geometry_hash {selected_ref.geometry_hash!r} does not "
            f"match provided geometry hash {geometry.geometry_hash!r}; "
            f"handoff rejected to prevent identity drift"
        )
    if selected_ref.candidate_id != geometry.candidate_id:
        raise HandoffGeometryMismatchError(
            f"Selection candidate_id {selected_ref.candidate_id!r} does not "
            f"match geometry candidate_id {geometry.candidate_id!r}"
        )

    return M3HandoffPackage(
        selected_ref=selected_ref,
        geometry=geometry,
    )


def deliver_to_m3(package: M3HandoffPackage) -> None:
    """
    Attempt delivery to M3 draft creation boundary.

    INTEGRATION BLOCKER:
    The M3 draft creation boundary interface is not available in this codebase
    snapshot.  This function raises HandoffMissingInterfaceError until M3 owner
    provides the interface.

    Expected missing contract:
      - Responsible owner: M3
      - Expected source:
          src/BuildMind.Application/Features/Editor/Contracts/IM3DraftCreationBoundary.cs
          (or Python adapter: python-services/app/editor/m3_draft_boundary.py)
      - Expected behaviour:
          accept M3HandoffPackage, create a draft plan, return M3DraftRef
          with draft_id, candidate_id, geometry_hash, land_revision_id,
          requirements_revision_id.
      - Must NOT modify the geometry or any revision bindings.

    When M3 provides the interface, replace this body with the actual call.
    """
    raise HandoffMissingInterfaceError(
        "M3 draft creation boundary interface is not available. "
        "Package is correctly prepared; delivery is blocked on M3 contract. "
        "See: M6-D06-Memory/05_BLOCKERS.md BLOCKER-M3-HANDOFF"
    )
