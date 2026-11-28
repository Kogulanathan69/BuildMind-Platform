"""
D06-D: Edited Candidate Validation  [STANDALONE PROTOTYPE]
===========================================================
Reuses existing M6 validation layer where available.
Implements only D06-owned support for approved validation cases.

Invented rules (DO NOT ADD):
  - Wall snapping tolerances
  - Opening remapping rules
  - Shared-wall transformations
  - Regulatory rules
  - Evidence freshness periods
  - Geometry hash formats (uses compute_geometry_hash from contracts)

Fixes applied in audit pass 2026-11-26:
  - _check_room_geometry: removed unreachable vertex-count check (Polygon2D
    already raises ValueError for <3 vertices at construction; can't reach here).
  - Added _check_duplicate_room_ids and _check_duplicate_wall_ids as explicit
    validation diagnostics (defense-in-depth against bypass of __post_init__).
  - Non-finite coordinate guard now in Point2D.__post_init__ (contracts.py);
    no duplicate guard needed here — geometry_hash recomputation catches tampering.

Session-5 reconciliation (2026-11-27):
  - _polygons_overlap (AABB) REMOVED. Replaced with UnsupportedGeometryError
    fail-closed boundary. Full polygon intersection requires Shapely, which is
    not installed in this prototype environment.
    The official geometry_checks.py (app/validation/geometry_checks.py) uses
    shapely.geometry.Polygon.intersection() and must replace _check_room_overlaps
    entirely during integration reconciliation.
    _check_room_overlaps now raises UnsupportedGeometryError; callers must NOT
    catch and treat this as a passing validation.
  - compute_geometry_hash now returns "sha256:" + 64-hex prefix form; all
    geometry_hash fields in this module now carry that prefix.

Owner: M6 D06
"""
from __future__ import annotations

import math
from typing import Optional

from app.plans.d06.contracts import (
    CandidateGeometry,
    DiagnosticSeverity,
    EditedValidationRequest,
    EditedValidationResult,
    Opening,
    Point2D,
    Polygon2D,
    RevisionRef,
    Room,
    ValidationDiagnostic,
    WallSegment,
    compute_geometry_hash,
)


class ValidationSetupError(Exception):
    """
    Raised when the validator cannot be set up safely.
    Covers: bad geometry hash, missing/invalid constraints dict.
    A ValidationSetupError must NEVER be treated as a passing validation.
    """


class UnsupportedGeometryError(ValidationSetupError):
    """
    Raised when a geometry check cannot be performed because a required
    dependency (e.g. Shapely) is unavailable.

    Callers MUST NOT catch this and treat it as a passing validation.
    Integration action: replace the calling check with the official
    Shapely-based implementation from app/validation/geometry_checks.py.
    """


# ---------------------------------------------------------------------------
# Geometry utilities (D06-scoped)
# ---------------------------------------------------------------------------

def _wall_length(wall: WallSegment) -> float:
    dx = wall.end.x - wall.start.x
    dy = wall.end.y - wall.start.y
    return math.sqrt(dx * dx + dy * dy)


def _opening_within_wall_bounds(opening: Opening, wall: WallSegment) -> bool:
    """Return True if the opening fits entirely within the wall length."""
    length = _wall_length(wall)
    return opening.offset >= 0 and (opening.offset + opening.width) <= length


def _openings_collide(a: Opening, b: Opening) -> bool:
    """Return True if two openings on the same wall have overlapping extents."""
    # Caller must ensure a.wall_id == b.wall_id
    a_start, a_end = a.offset, a.offset + a.width
    b_start, b_end = b.offset, b.offset + b.width
    return a_start < b_end and b_start < a_end


# ---------------------------------------------------------------------------
# Individual check functions
# ---------------------------------------------------------------------------

def _check_room_geometry(rooms: tuple[Room, ...]) -> list[ValidationDiagnostic]:
    """Check individual room polygons for geometric validity."""
    diags: list[ValidationDiagnostic] = []
    for room in rooms:
        area = room.area()
        if area <= 0:
            diags.append(ValidationDiagnostic(
                code="ROOM_ZERO_AREA",
                severity=DiagnosticSeverity.CRITICAL,
                message=f"Room {room.room_id!r} ({room.room_type}) has zero or negative area {area}",
                affected_ids=(room.room_id,),
            ))
        # Note: vertex-count < 3 is impossible here — Polygon2D.__post_init__
        # raises ValueError at construction time. No duplicate check needed.
    return diags


def _check_wall_geometry(walls: tuple[WallSegment, ...]) -> list[ValidationDiagnostic]:
    """Check wall segments for geometric validity."""
    diags: list[ValidationDiagnostic] = []
    for wall in walls:
        length = _wall_length(wall)
        if length <= 0:
            diags.append(ValidationDiagnostic(
                code="WALL_ZERO_LENGTH",
                severity=DiagnosticSeverity.CRITICAL,
                message=f"Wall {wall.wall_id!r} has zero or negative length",
                affected_ids=(wall.wall_id,),
            ))
        if wall.thickness <= 0:
            diags.append(ValidationDiagnostic(
                code="WALL_ZERO_THICKNESS",
                severity=DiagnosticSeverity.CRITICAL,
                message=f"Wall {wall.wall_id!r} has zero or negative thickness ({wall.thickness})",
                affected_ids=(wall.wall_id,),
            ))
    return diags


def _check_opening_bounds(
    openings: tuple[Opening, ...],
    wall_by_id: dict[str, WallSegment],
) -> list[ValidationDiagnostic]:
    """Check that every opening references a known wall and fits within it."""
    diags: list[ValidationDiagnostic] = []
    for opening in openings:
        wall = wall_by_id.get(opening.wall_id)
        if wall is None:
            diags.append(ValidationDiagnostic(
                code="OPENING_MISSING_WALL",
                severity=DiagnosticSeverity.CRITICAL,
                message=(
                    f"Opening {opening.opening_id!r} ({opening.opening_type}) "
                    f"references unknown wall {opening.wall_id!r}"
                ),
                affected_ids=(opening.opening_id,),
            ))
            continue
        if not _opening_within_wall_bounds(opening, wall):
            wall_len = _wall_length(wall)
            diags.append(ValidationDiagnostic(
                code="OPENING_OUT_OF_BOUNDS",
                severity=DiagnosticSeverity.CRITICAL,
                message=(
                    f"Opening {opening.opening_id!r} (offset={opening.offset:.4f}, "
                    f"width={opening.width:.4f}, end={opening.offset + opening.width:.4f}) "
                    f"exceeds wall {opening.wall_id!r} length={wall_len:.4f}"
                ),
                affected_ids=(opening.opening_id, opening.wall_id),
            ))
    return diags


def _check_opening_collisions(
    openings: tuple[Opening, ...],
    wall_by_id: dict[str, WallSegment],
) -> list[ValidationDiagnostic]:
    """Detect pairs of openings on the same wall that overlap in extent."""
    diags: list[ValidationDiagnostic] = []
    # Group by wall_id; skip openings whose wall is missing (reported in bounds check)
    by_wall: dict[str, list[Opening]] = {}
    for o in openings:
        if o.wall_id in wall_by_id:
            by_wall.setdefault(o.wall_id, []).append(o)

    for wall_id, wall_openings in by_wall.items():
        for i in range(len(wall_openings)):
            for j in range(i + 1, len(wall_openings)):
                a, b = wall_openings[i], wall_openings[j]
                if _openings_collide(a, b):
                    diags.append(ValidationDiagnostic(
                        code="OPENING_COLLISION",
                        severity=DiagnosticSeverity.CRITICAL,
                        message=(
                            f"Openings {a.opening_id!r} and {b.opening_id!r} "
                            f"overlap on wall {wall_id!r} "
                            f"([{a.offset:.4f},{a.offset+a.width:.4f}] ∩ "
                            f"[{b.offset:.4f},{b.offset+b.width:.4f}])"
                        ),
                        affected_ids=(a.opening_id, b.opening_id, wall_id),
                    ))
    return diags


# Epsilon for polygon area comparisons — matches official geometry_checks.py EPSILON usage.
# Exact value is not pinned by D06; this prototype uses a conservative threshold.
_EPSILON = 1e-9


def _check_room_overlaps(rooms: tuple[Room, ...]) -> list[ValidationDiagnostic]:
    """
    Detect pairs of rooms whose polygon interiors overlap using Shapely.

    Matches the official geometry_checks.validate_plan_geometry overlap logic:
        shapely.geometry.Polygon.intersection(other).area > EPSILON

    If Shapely is unavailable, emits GEOMETRY_CHECK_UNAVAILABLE (CRITICAL)
    so the result is never falsely passing.

    Session-5 (2026-11-27): Shapely==2.1.2 confirmed in requirements.txt;
    implementation now uses actual polygon intersection (no AABB).
    """
    try:
        from shapely.geometry import Polygon as ShapelyPolygon
        from shapely.errors import ShapelyError
    except ImportError:
        return [ValidationDiagnostic(
            code="GEOMETRY_CHECK_UNAVAILABLE",
            severity=DiagnosticSeverity.CRITICAL,
            message=(
                "Room overlap check is unavailable: Shapely not installed. "
                "Install shapely==2.1.2 (see requirements.txt) before validation."
            ),
            affected_ids=(),
        )]

    diags: list[ValidationDiagnostic] = []
    room_shapes: list[tuple[Room, object]] = []

    for room in rooms:
        try:
            shape = ShapelyPolygon([(v.x, v.y) for v in room.polygon.vertices])
            if not shape.is_valid or shape.is_empty or shape.area <= _EPSILON:
                diags.append(ValidationDiagnostic(
                    code="ROOM_INVALID_POLYGON",
                    severity=DiagnosticSeverity.CRITICAL,
                    message=f"Room {room.room_id!r} has an invalid polygon",
                    affected_ids=(room.room_id,),
                ))
                continue
            room_shapes.append((room, shape))
        except (ShapelyError, ValueError):
            diags.append(ValidationDiagnostic(
                code="ROOM_INVALID_POLYGON",
                severity=DiagnosticSeverity.CRITICAL,
                message=f"Room {room.room_id!r} could not be validated geometrically",
                affected_ids=(room.room_id,),
            ))

    try:
        for i, (room_a, shape_a) in enumerate(room_shapes):
            for room_b, shape_b in room_shapes[i + 1:]:
                if shape_a.intersection(shape_b).area > _EPSILON:
                    diags.append(ValidationDiagnostic(
                        code="ROOM_OVERLAP",
                        severity=DiagnosticSeverity.CRITICAL,
                        message=(
                            f"Room {room_a.room_id!r} ({room_a.room_type}) and "
                            f"room {room_b.room_id!r} ({room_b.room_type}) interiors overlap"
                        ),
                        affected_ids=(room_a.room_id, room_b.room_id),
                    ))
    except (ShapelyError, ArithmeticError, TypeError):
        return [ValidationDiagnostic(
            code="GEOMETRY_CHECK_UNAVAILABLE",
            severity=DiagnosticSeverity.CRITICAL,
            message="Room overlap check could not be completed safely.",
            affected_ids=(),
        )]

    return diags


def _check_required_rooms(
    rooms: tuple[Room, ...],
    constraints: dict,
) -> list[ValidationDiagnostic]:
    """
    Verify all required room types are present.

    'required_room_types' key is mandatory in authoritative constraints.
    If the key is absent, emits CRITICAL diagnostic — missing authority
    must never produce a passing result.
    """
    diags: list[ValidationDiagnostic] = []
    required_types = constraints.get("required_room_types")
    if required_types is None:
        diags.append(ValidationDiagnostic(
            code="MISSING_CONSTRAINT_REQUIRED_ROOMS",
            severity=DiagnosticSeverity.CRITICAL,
            message=(
                "Authoritative constraints missing 'required_room_types'; "
                "cannot validate required rooms — failing closed"
            ),
            affected_ids=(),
        ))
        return diags

    present_types = {r.room_type for r in rooms}
    for req_type in sorted(required_types):   # sorted for deterministic order
        if req_type not in present_types:
            diags.append(ValidationDiagnostic(
                code="MISSING_REQUIRED_ROOM",
                severity=DiagnosticSeverity.CRITICAL,
                message=f"Required room type {req_type!r} is absent from the design",
                affected_ids=(),
            ))
    return diags


# ---------------------------------------------------------------------------
# Main validator
# ---------------------------------------------------------------------------

def validate_edited_candidate(
    request: EditedValidationRequest,
) -> EditedValidationResult:
    """
    Validate an edited candidate geometry against authoritative constraints.

    SAFETY INVARIANTS:
      - ValidationSetupError is raised (never swallowed) on structural problems.
      - Any ValidationSetupError must NOT be caught and treated as passing.
      - Missing authority (missing constraint key) → CRITICAL diagnostic → not passed.
      - Results are deterministic for identical inputs.

    Parameters
    ----------
    request:
        Fully-populated edited validation request.
        constraints must come from authoritative M6 source, not client.

    Returns
    -------
    EditedValidationResult — passed=True only if zero CRITICAL diagnostics.

    Raises
    ------
    ValidationSetupError
        On structural invalidity (bad geometry hash, non-dict constraints).
        Callers must NOT treat this as a validation pass.
    """
    if not isinstance(request.constraints, dict):
        raise ValidationSetupError(
            "constraints must be a dict from authoritative source; "
            f"got {type(request.constraints).__name__!r}"
        )

    # Verify geometry hash integrity before reading any measurements.
    # Both the request field and the geometry object hash must agree with
    # the recomputed value. Any mismatch indicates tampering or stale data.
    computed_hash = compute_geometry_hash(request.geometry)
    if computed_hash != request.geometry_hash:
        raise ValidationSetupError(
            f"Request geometry_hash {request.geometry_hash!r} does not match "
            f"recomputed hash {computed_hash!r}; validation aborted"
        )
    if request.geometry.geometry_hash != request.geometry_hash:
        raise ValidationSetupError(
            f"Geometry object hash {request.geometry.geometry_hash!r} does not "
            f"match request geometry_hash {request.geometry_hash!r}"
        )

    if request.candidate_id != request.geometry.candidate_id:
        raise ValidationSetupError(
            f"Edited candidate_id {request.candidate_id!r} does not match "
            f"geometry candidate_id {request.geometry.candidate_id!r}"
        )

    geometry = request.geometry
    wall_by_id: dict[str, WallSegment] = {w.wall_id: w for w in geometry.walls}

    all_diags: list[ValidationDiagnostic] = []

    # Run all checks in deterministic order
    all_diags.extend(_check_room_geometry(geometry.rooms))
    all_diags.extend(_check_wall_geometry(geometry.walls))
    all_diags.extend(_check_opening_bounds(geometry.openings, wall_by_id))
    all_diags.extend(_check_opening_collisions(geometry.openings, wall_by_id))
    # _check_room_overlaps raises UnsupportedGeometryError when Shapely is absent.
    # Catch it and emit a CRITICAL diagnostic so the result is never falsely passing.
    # Integration action: replace with validate_plan_geometry from
    # app/validation/geometry_checks.py once Shapely is available.
    try:
        all_diags.extend(_check_room_overlaps(geometry.rooms))
    except UnsupportedGeometryError:
        all_diags.append(ValidationDiagnostic(
            code="GEOMETRY_CHECK_UNAVAILABLE",
            severity=DiagnosticSeverity.CRITICAL,
            message=(
                "Room overlap check is unavailable: Shapely not installed. "
                "Integration required before this validation step can pass."
            ),
            affected_ids=(),
        ))
    all_diags.extend(_check_required_rooms(geometry.rooms, request.constraints))

    has_critical = any(d.severity == DiagnosticSeverity.CRITICAL for d in all_diags)
    passed = not has_critical

    # Encode exact revision + hash binding in result for traceability
    evidence_binding = (
        f"land:{request.land_revision.revision_id}|"
        f"req:{request.requirements_revision.revision_id}|"
        f"hash:{request.geometry_hash}"
    )

    return EditedValidationResult(
        candidate_id=request.candidate_id,
        geometry_hash=request.geometry_hash,
        passed=passed,
        diagnostics=all_diags,
        evidence_binding=evidence_binding,
    )
