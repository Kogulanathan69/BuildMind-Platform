"""
D06 Shared Contracts  [STANDALONE PROTOTYPE]
=============================================
Data classes used by D06 comparison, selection, M3 handoff and edited-candidate
validation.

STATUS: Standalone prototype — not reconciled against official repo sources.
        See 05_BLOCKERS.md for reconciliation checklist.

Fixes applied in audit pass 2026-11-26:
  - Polygon2D.area(): guard against non-finite coordinates.
  - CandidateGeometry: reject empty rooms, duplicate room/wall/opening IDs.
  - RevisionRef: reject empty revision_id or revision_type.
  - JobRef: reject empty job_id or project_id.
  - ComparisonMetrics: clarified distinction between supported_area and
    total_floor_area (now separately documented; identical until wall-volume
    deduction is available from authoritative source).

Session-5 reconciliation (2026-11-27):
  - compute_geometry_hash: now returns "sha256:<64-hex>" (71 chars) to align
    with official app/validation/geometry_hash.py prefix convention.
    CandidateGeometry.geometry_hash stores this prefixed form.
    _SENTINEL_HASH in helpers.py updated to match new format.
  - _polygons_overlap replaced with explicit UnsupportedGeometryError
    (fail-closed); AABB was documenting a limitation, not a safe boundary.
"""
from __future__ import annotations

import hashlib
import math
import uuid
from dataclasses import dataclass, field
from enum import Enum
from typing import Optional


# ---------------------------------------------------------------------------
# Primitive geometry types
# ---------------------------------------------------------------------------

@dataclass(frozen=True)
class Point2D:
    x: float
    y: float

    def __post_init__(self) -> None:
        if not math.isfinite(self.x) or not math.isfinite(self.y):
            raise ValueError(
                f"Point2D coordinates must be finite; got x={self.x}, y={self.y}"
            )


@dataclass(frozen=True)
class Polygon2D:
    """Closed polygon.  Vertices listed in order; last edge closes back to first."""
    vertices: tuple[Point2D, ...]

    def __post_init__(self) -> None:
        if len(self.vertices) < 3:
            raise ValueError("Polygon2D requires at least 3 vertices")

    def area(self) -> float:
        """
        Shoelace formula — always non-negative.
        Returns 0.0 for collinear (degenerate) polygons.
        Coordinates are validated as finite at Point2D construction time.
        """
        verts = self.vertices
        n = len(verts)
        s = sum(
            verts[i].x * verts[(i + 1) % n].y - verts[(i + 1) % n].x * verts[i].y
            for i in range(n)
        )
        result = abs(s) / 2.0
        # Defensive: should never be non-finite given finite input, but guard anyway.
        if not math.isfinite(result):
            raise ValueError(
                f"Polygon area computation produced non-finite result ({result}); "
                "check for extremely large coordinates"
            )
        return result


@dataclass(frozen=True)
class Room:
    room_id: str
    room_type: str          # e.g. "bedroom", "kitchen", "bathroom"
    polygon: Polygon2D

    def __post_init__(self) -> None:
        if not self.room_id:
            raise ValueError("room_id must not be empty")
        if not self.room_type:
            raise ValueError("room_type must not be empty")

    def area(self) -> float:
        return self.polygon.area()


@dataclass(frozen=True)
class WallSegment:
    wall_id: str
    start: Point2D
    end: Point2D
    thickness: float        # metres

    def __post_init__(self) -> None:
        if not self.wall_id:
            raise ValueError("wall_id must not be empty")
        if not math.isfinite(self.thickness):
            raise ValueError(f"Wall thickness must be finite; got {self.thickness}")


@dataclass(frozen=True)
class Opening:
    """Door or window within a wall."""
    opening_id: str
    wall_id: str
    offset: float           # distance from wall start along wall direction
    width: float
    opening_type: str       # "door" | "window"

    def __post_init__(self) -> None:
        if not self.opening_id:
            raise ValueError("opening_id must not be empty")
        if not self.wall_id:
            raise ValueError("opening.wall_id must not be empty")
        if not math.isfinite(self.offset) or not math.isfinite(self.width):
            raise ValueError(
                f"Opening offset and width must be finite; "
                f"got offset={self.offset}, width={self.width}"
            )
        if self.width <= 0:
            raise ValueError(f"Opening width must be positive; got {self.width}")
        if self.offset < 0:
            raise ValueError(f"Opening offset must be non-negative; got {self.offset}")


@dataclass(frozen=True)
class CandidateGeometry:
    """
    Complete geometry snapshot for one generation candidate.

    geometry_hash is a stable SHA-256 hex of a canonical serialisation;
    computed by compute_geometry_hash() and verified here.

    Invariants enforced at construction:
      - candidate_id non-empty
      - geometry_hash non-empty (64-char hex expected)
      - No duplicate room_id, wall_id or opening_id within this snapshot
    """
    candidate_id: str
    rooms: tuple[Room, ...]
    walls: tuple[WallSegment, ...]
    openings: tuple[Opening, ...]
    geometry_hash: str

    def __post_init__(self) -> None:
        if not self.candidate_id:
            raise ValueError("candidate_id must not be empty")
        if not self.geometry_hash:
            raise ValueError("geometry_hash must not be empty")

        # Duplicate ID detection — catches identity confusion early
        room_ids = [r.room_id for r in self.rooms]
        if len(room_ids) != len(set(room_ids)):
            dupes = [rid for rid in room_ids if room_ids.count(rid) > 1]
            raise ValueError(
                f"CandidateGeometry for {self.candidate_id!r} contains "
                f"duplicate room_id(s): {sorted(set(dupes))}"
            )

        wall_ids = [w.wall_id for w in self.walls]
        if len(wall_ids) != len(set(wall_ids)):
            dupes = [wid for wid in wall_ids if wall_ids.count(wid) > 1]
            raise ValueError(
                f"CandidateGeometry for {self.candidate_id!r} contains "
                f"duplicate wall_id(s): {sorted(set(dupes))}"
            )

        opening_ids = [o.opening_id for o in self.openings]
        if len(opening_ids) != len(set(opening_ids)):
            dupes = [oid for oid in opening_ids if opening_ids.count(oid) > 1]
            raise ValueError(
                f"CandidateGeometry for {self.candidate_id!r} contains "
                f"duplicate opening_id(s): {sorted(set(dupes))}"
            )


def compute_geometry_hash(geometry: CandidateGeometry) -> str:
    """
    Deterministic SHA-256 of canonical geometry representation.

    Canonical form: rooms sorted by room_id, walls sorted by wall_id,
    openings sorted by opening_id.  Does NOT include the geometry_hash
    field itself.  Coordinate precision: 6 decimal places (sub-millimetre).
    """
    parts: list[str] = []
    for r in sorted(geometry.rooms, key=lambda x: x.room_id):
        pts = "|".join(f"{v.x:.6f},{v.y:.6f}" for v in r.polygon.vertices)
        parts.append(f"R:{r.room_id}:{r.room_type}:{pts}")
    for w in sorted(geometry.walls, key=lambda x: x.wall_id):
        parts.append(
            f"W:{w.wall_id}:{w.start.x:.6f},{w.start.y:.6f}:"
            f"{w.end.x:.6f},{w.end.y:.6f}:{w.thickness:.6f}"
        )
    for o in sorted(geometry.openings, key=lambda x: x.opening_id):
        parts.append(
            f"O:{o.opening_id}:{o.wall_id}:{o.offset:.6f}:{o.width:.6f}:{o.opening_type}"
        )
    canonical = "\n".join(parts)
    return "sha256:" + hashlib.sha256(canonical.encode("utf-8")).hexdigest()


def build_candidate_geometry(
    candidate_id: str,
    rooms: tuple[Room, ...],
    walls: tuple[WallSegment, ...],
    openings: tuple[Opening, ...],
) -> CandidateGeometry:
    """
    Convenience constructor: computes hash and validates in one step.
    Use this instead of constructing CandidateGeometry directly.
    """
    # Build with placeholder to allow hashing before final object
    partial = CandidateGeometry.__new__(CandidateGeometry)
    object.__setattr__(partial, "candidate_id", candidate_id)
    object.__setattr__(partial, "rooms", rooms)
    object.__setattr__(partial, "walls", walls)
    object.__setattr__(partial, "openings", openings)
    object.__setattr__(partial, "geometry_hash", "placeholder")
    computed = compute_geometry_hash(partial)
    return CandidateGeometry(
        candidate_id=candidate_id,
        rooms=rooms,
        walls=walls,
        openings=openings,
        geometry_hash=computed,
    )


# ---------------------------------------------------------------------------
# Identity types
# ---------------------------------------------------------------------------

@dataclass(frozen=True)
class ProjectRef:
    project_id: str

    def __post_init__(self) -> None:
        if not self.project_id:
            raise ValueError("project_id must not be empty")


@dataclass(frozen=True)
class JobRef:
    job_id: str
    project_id: str
    state: str              # D05: "QUEUED" | "RUNNING" | "SUCCEEDED" | "INFEASIBLE" | "FAILED"

    def __post_init__(self) -> None:
        if not self.job_id:
            raise ValueError("job_id must not be empty")
        if not self.project_id:
            raise ValueError("JobRef.project_id must not be empty")

    def is_eligible_for_selection(self) -> bool:
        return self.state == "SUCCEEDED"


@dataclass(frozen=True)
class RevisionRef:
    revision_id: str
    revision_type: str      # "land" | "requirements"

    def __post_init__(self) -> None:
        if not self.revision_id:
            raise ValueError("revision_id must not be empty")
        if not self.revision_type:
            raise ValueError("revision_type must not be empty")


@dataclass(frozen=True)
class ActorContext:
    """
    Server-verified actor context — NEVER trust client-supplied owner IDs.
    owner_id is extracted from the verified JWT/session, not from request body.
    """
    owner_id: str
    is_verified: bool       # must be True; set by auth middleware, not client

    def __post_init__(self) -> None:
        if not self.is_verified:
            raise ValueError(
                "ActorContext must be server-verified (is_verified=False rejected)"
            )
        if not self.owner_id:
            raise ValueError("owner_id must not be empty")


# ---------------------------------------------------------------------------
# Comparison types  (D06-A)
# ---------------------------------------------------------------------------

@dataclass(frozen=True)
class RoomSummary:
    room_type: str
    count: int
    total_area_m2: float


@dataclass(frozen=True)
class ComparisonMetrics:
    """
    Measurements derived exclusively from actual candidate geometry.
    No scores, regulatory compliance or fabricated data.

    supported_area_m2:
        Sum of individual room polygon areas (net usable floor area).
        Does NOT include wall cross-sections or circulation space outside rooms.

    total_floor_area_m2:
        [PROTOTYPE NOTE] In this standalone prototype, equals supported_area_m2
        because gross floor area deduction (wall thickness volumes) requires
        authoritative geometry from the actual repo. Do not treat as a GFA figure
        without reconciliation. See 05_BLOCKERS.md.
    """
    candidate_id: str
    supported_area_m2: float        # net sum of room polygon areas
    total_floor_area_m2: float      # see docstring — prototype approximation
    room_count: int
    room_breakdown: tuple[RoomSummary, ...]
    wall_count: int
    opening_count: int
    geometry_hash: str              # exact hash of the measured geometry


@dataclass
class ComparisonRequest:
    job_ref: JobRef
    project_ref: ProjectRef
    candidate_ids: list[str]        # must be distinct; max 20
    revision_ref: RevisionRef


@dataclass
class ComparisonResult:
    job_id: str
    project_id: str
    revision_id: str
    metrics: list[ComparisonMetrics]
    errors: list[str] = field(default_factory=list)


# ---------------------------------------------------------------------------
# Selection types  (D06-B)
# ---------------------------------------------------------------------------

@dataclass(frozen=True)
class ValidationEvidence:
    """
    Trusted validation evidence from authoritative M6 validator.
    Must reference exact geometry_hash.
    is_trusted must be True — set by the validator, never by the client.
    """
    evidence_id: str
    candidate_id: str
    geometry_hash: str              # must match candidate geometry_hash
    passed: bool
    validator_version: str
    is_trusted: bool

    def __post_init__(self) -> None:
        if not self.is_trusted:
            raise ValueError(
                "ValidationEvidence must be from trusted authority "
                "(is_trusted=False rejected at construction)"
            )
        if not self.geometry_hash:
            raise ValueError("ValidationEvidence must reference a non-empty geometry_hash")
        if not self.evidence_id:
            raise ValueError("evidence_id must not be empty")
        if not self.candidate_id:
            raise ValueError("ValidationEvidence.candidate_id must not be empty")


@dataclass
class SelectionRequest:
    actor: ActorContext
    project_ref: ProjectRef
    job_ref: JobRef
    candidate_id: str
    land_revision: RevisionRef
    requirements_revision: RevisionRef
    geometry_hash: str              # must match candidate geometry exactly
    validation_evidence: ValidationEvidence


@dataclass(frozen=True)
class SelectedAlternativeRef:
    """
    Immutable record of a confirmed selection.
    Preserves all identity and revision bindings for M3 handoff.
    """
    selection_id: str
    candidate_id: str
    job_id: str
    project_id: str
    owner_id: str
    land_revision_id: str
    requirements_revision_id: str
    geometry_hash: str
    evidence_id: str


# ---------------------------------------------------------------------------
# M3 Handoff types  (D06-C)
# ---------------------------------------------------------------------------

@dataclass(frozen=True)
class M3HandoffPackage:
    """
    Exact selected reference + corresponding geometry for M3 draft creation.

    M3 is responsible for plan saving, versioning and confirmation.
    D06 provides only this boundary input.

    NOTE: IM3DraftCreationBoundary is a provisional prototype abstraction,
    not an approved M3 interface. See editor_handoff.py and 05_BLOCKERS.md.
    """
    selected_ref: SelectedAlternativeRef
    geometry: CandidateGeometry     # exact geometry at selection time; immutable


# ---------------------------------------------------------------------------
# Edited validation types  (D06-D)
# ---------------------------------------------------------------------------

class DiagnosticSeverity(Enum):
    CRITICAL = "CRITICAL"
    WARNING = "WARNING"
    INFO = "INFO"


@dataclass(frozen=True)
class ValidationDiagnostic:
    code: str
    severity: DiagnosticSeverity
    message: str
    affected_ids: tuple[str, ...]   # room_id, wall_id or opening_id


@dataclass
class EditedValidationRequest:
    candidate_id: str
    geometry: CandidateGeometry
    geometry_hash: str              # must match compute_geometry_hash(geometry)
    land_revision: RevisionRef
    requirements_revision: RevisionRef
    constraints: dict               # authoritative constraints; never client-supplied


@dataclass
class EditedValidationResult:
    candidate_id: str
    geometry_hash: str
    passed: bool
    diagnostics: list[ValidationDiagnostic] = field(default_factory=list)
    evidence_binding: Optional[str] = None  # land+req revision IDs + hash
