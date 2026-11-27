"""
D06 Shared test helpers — isolated test doubles.
All doubles are explicitly labeled ISOLATED and must NOT be used in production.

Fixes applied in audit pass 2026-11-26:
  - make_trusted_evidence: default geometry_hash was "" which raises ValueError
    at ValidationEvidence construction (geometry_hash must be non-empty).
    Callers must now always pass geometry_hash explicitly or use a valid sentinel.
  - build_geometry helper extracted to module level (was duplicated in test files).
  - Added make_valid_geometry_with_rooms for custom room layouts.
"""
from __future__ import annotations

from app.plans.d06.contracts import (
    ActorContext,
    CandidateGeometry,
    JobRef,
    Opening,
    Point2D,
    Polygon2D,
    ProjectRef,
    RevisionRef,
    Room,
    SelectionRequest,
    ValidationEvidence,
    WallSegment,
    build_candidate_geometry,
    compute_geometry_hash,
)

# Sentinel non-empty hash used when a placeholder value is needed in a test
# that isn't testing the hash field itself.
# Format matches compute_geometry_hash output: "sha256:" + 64 hex chars = 71 chars.
_SENTINEL_HASH = "sha256:" + "a" * 64


# ---------------------------------------------------------------------------
# ISOLATED geometry factories
# ---------------------------------------------------------------------------

def make_square_room(room_id: str, room_type: str, offset_x: float = 0.0, side: float = 4.0) -> Room:
    """ISOLATED: Square room polygon with known area = side²."""
    verts = (
        Point2D(offset_x, 0.0),
        Point2D(offset_x + side, 0.0),
        Point2D(offset_x + side, side),
        Point2D(offset_x, side),
    )
    return Room(room_id=room_id, room_type=room_type, polygon=Polygon2D(vertices=verts))


def make_wall(wall_id: str, length: float = 4.0, thickness: float = 0.2) -> WallSegment:
    """ISOLATED: Horizontal wall of given length."""
    return WallSegment(
        wall_id=wall_id,
        start=Point2D(0.0, 0.0),
        end=Point2D(length, 0.0),
        thickness=thickness,
    )


def build_geometry(
    rooms: tuple,
    walls: tuple,
    openings: tuple,
    candidate_id: str = "cand-1",
) -> CandidateGeometry:
    """ISOLATED: Build CandidateGeometry with correctly computed hash."""
    return build_candidate_geometry(
        candidate_id=candidate_id,
        rooms=tuple(rooms),
        walls=tuple(walls),
        openings=tuple(openings),
    )


def make_valid_geometry(candidate_id: str = "cand-1") -> CandidateGeometry:
    """
    ISOLATED: Two non-overlapping square rooms (bedroom + kitchen), one wall, one door.
    Room r1: bedroom 4×4 at x=0,  area=16 m²
    Room r2: kitchen 4×4 at x=5,  area=16 m²
    Total supported area: 32 m²
    """
    rooms = (
        make_square_room("r1", "bedroom", offset_x=0.0, side=4.0),
        make_square_room("r2", "kitchen", offset_x=5.0, side=4.0),
    )
    walls = (make_wall("w1", length=4.0),)
    openings = (
        Opening(opening_id="o1", wall_id="w1", offset=1.0, width=0.9, opening_type="door"),
    )
    return build_geometry(rooms, walls, openings, candidate_id)


def make_valid_geometry_with_rooms(
    candidate_id: str,
    room_specs: list[tuple[str, str, float, float]],  # (id, type, offset_x, side)
) -> CandidateGeometry:
    """ISOLATED: Custom room layout for parametric testing."""
    rooms = tuple(
        make_square_room(rid, rtype, ox, side)
        for rid, rtype, ox, side in room_specs
    )
    walls = (make_wall("w1", length=max(ox + side for _, _, ox, side in room_specs)),)
    openings = ()
    return build_geometry(rooms, walls, openings, candidate_id)


# ---------------------------------------------------------------------------
# ISOLATED identity factories
# ---------------------------------------------------------------------------

def make_verified_actor(owner_id: str = "owner-123") -> ActorContext:
    """ISOLATED: Server-verified actor."""
    return ActorContext(owner_id=owner_id, is_verified=True)


def make_job_ref(
    job_id: str = "job-1",
    project_id: str = "proj-1",
    state: str = "COMPLETED",
) -> JobRef:
    """ISOLATED: Job reference."""
    return JobRef(job_id=job_id, project_id=project_id, state=state)


def make_project_ref(project_id: str = "proj-1") -> ProjectRef:
    """ISOLATED: Project reference."""
    return ProjectRef(project_id=project_id)


def make_land_rev(revision_id: str = "land-rev-1") -> RevisionRef:
    """ISOLATED: Land revision reference."""
    return RevisionRef(revision_id=revision_id, revision_type="land")


def make_req_rev(revision_id: str = "req-rev-1") -> RevisionRef:
    """ISOLATED: Requirements revision reference."""
    return RevisionRef(revision_id=revision_id, revision_type="requirements")


def make_trusted_evidence(
    candidate_id: str = "cand-1",
    geometry_hash: str = _SENTINEL_HASH,  # FIXED: was "" which raised ValueError
    passed: bool = True,
    evidence_id: str = "ev-1",
) -> ValidationEvidence:
    """
    ISOLATED: Trusted passing validation evidence.

    geometry_hash must be a non-empty string. Callers should always pass
    the actual geometry_hash from the geometry under test.
    """
    return ValidationEvidence(
        evidence_id=evidence_id,
        candidate_id=candidate_id,
        geometry_hash=geometry_hash,
        passed=passed,
        validator_version="m6-v1.0-isolated",
        is_trusted=True,
    )


def make_selection_request(
    geometry: CandidateGeometry,
    actor: ActorContext = None,
    job_ref: JobRef = None,
    project_ref: ProjectRef = None,
    land_rev: RevisionRef = None,
    req_rev: RevisionRef = None,
    evidence: ValidationEvidence = None,
) -> SelectionRequest:
    """ISOLATED: Build a fully-valid selection request for the given geometry."""
    actor = actor or make_verified_actor()
    job_ref = job_ref or make_job_ref()
    project_ref = project_ref or make_project_ref()
    land_rev = land_rev or make_land_rev()
    req_rev = req_rev or make_req_rev()
    evidence = evidence or make_trusted_evidence(
        candidate_id=geometry.candidate_id,
        geometry_hash=geometry.geometry_hash,   # always pass real hash
    )
    return SelectionRequest(
        actor=actor,
        project_ref=project_ref,
        job_ref=job_ref,
        candidate_id=geometry.candidate_id,
        land_revision=land_rev,
        requirements_revision=req_rev,
        geometry_hash=geometry.geometry_hash,
        validation_evidence=evidence,
    )
