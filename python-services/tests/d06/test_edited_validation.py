"""
D06-D: Edited Candidate Validation tests — ISOLATED
Covers: valid candidate, room geometry, wall geometry, opening bounds,
        opening collisions, room overlaps, required rooms, missing constraints,
        geometry hash mismatch, non-finite coordinates, deterministic results.

Updated in audit pass 2026-11-26:
  - Use new helpers API (build_geometry, make_square_room, make_wall).
  - Added tests for non-finite coordinates, adjacent-rooms no-overlap,
    empty-constraints dict, and opening at exact wall end.
"""
from __future__ import annotations

import pytest

from app.plans.d06.edited_validation import (
    ValidationSetupError,
    validate_edited_candidate,
)
from app.plans.d06.contracts import (
    CandidateGeometry,
    DiagnosticSeverity,
    EditedValidationRequest,
    Opening,
    Point2D,
    Polygon2D,
    Room,
    WallSegment,
    build_candidate_geometry,
    compute_geometry_hash,
)
from tests.d06.helpers import (
    build_geometry,
    make_land_rev,
    make_req_rev,
    make_square_room,
    make_valid_geometry,
    make_wall,
)

DEFAULT_CONSTRAINTS = {"required_room_types": ["bedroom", "kitchen"]}


def _req(geometry, constraints=None, land_rev=None, req_rev=None):
    return EditedValidationRequest(
        candidate_id=geometry.candidate_id,
        geometry=geometry,
        geometry_hash=geometry.geometry_hash,
        land_revision=land_rev or make_land_rev(),
        requirements_revision=req_rev or make_req_rev(),
        constraints=constraints if constraints is not None else DEFAULT_CONSTRAINTS,
    )


# ---------------------------------------------------------------------------
# Valid case
# ---------------------------------------------------------------------------

class TestValidCandidate:
    def test_valid_geometry_passes(self):
        """Clean geometry with no overlapping rooms passes all checks (Shapely installed)."""
        geom = make_valid_geometry("cand-1")
        result = validate_edited_candidate(_req(geom))
        assert result.passed is True
        assert result.candidate_id == "cand-1"
        assert result.geometry_hash == geom.geometry_hash
        assert not any(d.severity == DiagnosticSeverity.CRITICAL for d in result.diagnostics)

    def test_evidence_binding_contains_all_revision_ids_and_hash(self):
        geom = make_valid_geometry("cand-1")
        result = validate_edited_candidate(_req(geom))
        assert "land-rev-1" in result.evidence_binding
        assert "req-rev-1" in result.evidence_binding
        assert geom.geometry_hash in result.evidence_binding

    def test_deterministic_results(self):
        geom = make_valid_geometry("cand-1")
        r1 = validate_edited_candidate(_req(geom))
        r2 = validate_edited_candidate(_req(geom))
        assert r1.passed == r2.passed
        assert len(r1.diagnostics) == len(r2.diagnostics)
        assert r1.evidence_binding == r2.evidence_binding
        assert [d.code for d in r1.diagnostics] == [d.code for d in r2.diagnostics]

    def test_adjacent_rooms_touching_boundary_do_not_trigger_overlap(self):
        """Rooms sharing one edge exactly — Shapely polygon intersection area = 0 → no ROOM_OVERLAP."""
        # r1: x=[0,4], r2: x=[4,8] — polygons touch at x=4 but do not share interior area
        r1 = make_square_room("r1", "bedroom", offset_x=0.0, side=4.0)
        r2 = make_square_room("r2", "kitchen", offset_x=4.0, side=4.0)
        geom = build_geometry((r1, r2), (make_wall("w1", length=8.0),), ())
        result = validate_edited_candidate(_req(geom))
        overlap_diags = [d for d in result.diagnostics if d.code == "ROOM_OVERLAP"]
        assert len(overlap_diags) == 0, f"Adjacent rooms falsely flagged as overlapping: {overlap_diags}"


# ---------------------------------------------------------------------------
# Room geometry
# ---------------------------------------------------------------------------

class TestRoomGeometry:
    def test_collinear_zero_area_room_fails(self):
        """Three collinear points form a degenerate polygon with area=0."""
        bad_poly = Polygon2D(vertices=(Point2D(0, 0), Point2D(1, 0), Point2D(2, 0)))
        rooms = (
            Room(room_id="r1", room_type="bedroom", polygon=bad_poly),
            make_square_room("r2", "kitchen", offset_x=5.0),
        )
        geom = build_geometry(rooms, (make_wall("w1"),), (Opening("o1", "w1", 1.0, 0.9, "door"),))
        result = validate_edited_candidate(_req(geom))
        assert result.passed is False
        assert any(d.code == "ROOM_ZERO_AREA" for d in result.diagnostics)

    def test_non_finite_coordinates_rejected_at_construction(self):
        """Point2D with nan/inf must raise at construction, not silently flow through."""
        with pytest.raises(ValueError, match="finite"):
            Point2D(float("nan"), 0.0)
        with pytest.raises(ValueError, match="finite"):
            Point2D(0.0, float("inf"))


# ---------------------------------------------------------------------------
# Wall geometry
# ---------------------------------------------------------------------------

class TestWallGeometry:
    def test_zero_length_wall_fails(self):
        rooms = (make_square_room("r1", "bedroom"), make_square_room("r2", "kitchen", 5.0))
        bad_wall = WallSegment("w1", Point2D(1, 1), Point2D(1, 1), 0.2)
        geom = build_geometry(rooms, (bad_wall,), ())
        result = validate_edited_candidate(_req(geom))
        assert result.passed is False
        assert any(d.code == "WALL_ZERO_LENGTH" for d in result.diagnostics)

    def test_zero_thickness_wall_fails(self):
        rooms = (make_square_room("r1", "bedroom"), make_square_room("r2", "kitchen", 5.0))
        bad_wall = WallSegment("w1", Point2D(0, 0), Point2D(4, 0), 0.0)
        geom = build_geometry(rooms, (bad_wall,), ())
        result = validate_edited_candidate(_req(geom))
        assert result.passed is False
        assert any(d.code == "WALL_ZERO_THICKNESS" for d in result.diagnostics)

    def test_negative_thickness_wall_fails(self):
        rooms = (make_square_room("r1", "bedroom"), make_square_room("r2", "kitchen", 5.0))
        bad_wall = WallSegment("w1", Point2D(0, 0), Point2D(4, 0), -0.1)
        geom = build_geometry(rooms, (bad_wall,), ())
        result = validate_edited_candidate(_req(geom))
        assert result.passed is False
        assert any(d.code == "WALL_ZERO_THICKNESS" for d in result.diagnostics)


# ---------------------------------------------------------------------------
# Opening bounds
# ---------------------------------------------------------------------------

class TestOpeningBounds:
    def test_opening_beyond_wall_end_fails(self):
        rooms = (make_square_room("r1", "bedroom"), make_square_room("r2", "kitchen", 5.0))
        wall = make_wall("w1", length=3.0)
        bad = Opening("o1", "w1", offset=2.5, width=1.0, opening_type="door")
        geom = build_geometry(rooms, (wall,), (bad,))
        result = validate_edited_candidate(_req(geom))
        assert result.passed is False
        assert any(d.code == "OPENING_OUT_OF_BOUNDS" for d in result.diagnostics)

    def test_opening_at_exact_wall_end_passes(self):
        """Opening that fills exactly to wall end is valid."""
        rooms = (make_square_room("r1", "bedroom"), make_square_room("r2", "kitchen", 5.0))
        wall = make_wall("w1", length=4.0)
        exact = Opening("o1", "w1", offset=3.1, width=0.9, opening_type="door")  # 3.1+0.9=4.0
        geom = build_geometry(rooms, (wall,), (exact,))
        result = validate_edited_candidate(_req(geom))
        assert not any(d.code == "OPENING_OUT_OF_BOUNDS" for d in result.diagnostics)

    def test_opening_references_missing_wall_fails(self):
        rooms = (make_square_room("r1", "bedroom"), make_square_room("r2", "kitchen", 5.0))
        orphan = Opening("o1", "w-nonexistent", offset=0.5, width=0.9, opening_type="door")
        geom = build_geometry(rooms, (make_wall("w1"),), (orphan,))
        result = validate_edited_candidate(_req(geom))
        assert result.passed is False
        assert any(d.code == "OPENING_MISSING_WALL" for d in result.diagnostics)

    def test_opening_with_negative_offset_rejected_at_construction(self):
        """Opening offset < 0 must raise at construction, not in validation."""
        with pytest.raises(ValueError, match="offset"):
            Opening("o1", "w1", offset=-0.1, width=0.9, opening_type="door")

    def test_opening_with_zero_width_rejected_at_construction(self):
        with pytest.raises(ValueError, match="width"):
            Opening("o1", "w1", offset=0.5, width=0.0, opening_type="door")


# ---------------------------------------------------------------------------
# Opening collisions
# ---------------------------------------------------------------------------

class TestOpeningCollisions:
    def test_overlapping_openings_on_same_wall_fail(self):
        rooms = (make_square_room("r1", "bedroom"), make_square_room("r2", "kitchen", 5.0))
        wall = make_wall("w1", length=5.0)
        o1 = Opening("o1", "w1", offset=1.0, width=1.5, opening_type="door")
        o2 = Opening("o2", "w1", offset=2.0, width=1.0, opening_type="window")
        geom = build_geometry(rooms, (wall,), (o1, o2))
        result = validate_edited_candidate(_req(geom))
        assert result.passed is False
        assert any(d.code == "OPENING_COLLISION" for d in result.diagnostics)

    def test_touching_openings_at_exact_boundary_pass(self):
        """o1 ends at 1.9; o2 starts at 1.9 — touching, not overlapping."""
        rooms = (make_square_room("r1", "bedroom"), make_square_room("r2", "kitchen", 5.0))
        wall = make_wall("w1", length=5.0)
        o1 = Opening("o1", "w1", offset=1.0, width=0.9, opening_type="door")   # ends 1.9
        o2 = Opening("o2", "w1", offset=1.9, width=0.9, opening_type="window") # starts 1.9
        geom = build_geometry(rooms, (wall,), (o1, o2))
        result = validate_edited_candidate(_req(geom))
        assert not any(d.code == "OPENING_COLLISION" for d in result.diagnostics)

    def test_non_overlapping_openings_pass(self):
        rooms = (make_square_room("r1", "bedroom"), make_square_room("r2", "kitchen", 5.0))
        wall = make_wall("w1", length=5.0)
        o1 = Opening("o1", "w1", offset=0.5, width=0.9, opening_type="door")
        o2 = Opening("o2", "w1", offset=2.0, width=0.9, opening_type="window")
        geom = build_geometry(rooms, (wall,), (o1, o2))
        result = validate_edited_candidate(_req(geom))
        assert not any(d.code == "OPENING_COLLISION" for d in result.diagnostics)

    def test_openings_on_different_walls_no_collision(self):
        rooms = (make_square_room("r1", "bedroom"), make_square_room("r2", "kitchen", 5.0))
        w1 = make_wall("w1", length=4.0)
        w2 = WallSegment("w2", Point2D(0, 4), Point2D(4, 4), 0.2)
        o1 = Opening("o1", "w1", offset=1.0, width=0.9, opening_type="door")
        o2 = Opening("o2", "w2", offset=1.0, width=0.9, opening_type="door")
        geom = build_geometry(rooms, (w1, w2), (o1, o2))
        result = validate_edited_candidate(_req(geom))
        assert not any(d.code == "OPENING_COLLISION" for d in result.diagnostics)


# ---------------------------------------------------------------------------
# Room overlaps
# ---------------------------------------------------------------------------

class TestRoomOverlaps:
    def test_fully_overlapping_rooms_fail(self):
        """Two rooms at same position — Shapely intersection area > epsilon → ROOM_OVERLAP CRITICAL."""
        r1 = make_square_room("r1", "bedroom", 0.0)
        r2 = make_square_room("r2", "kitchen", 0.0)  # same position → full overlap
        geom = build_geometry((r1, r2), (make_wall("w1"),), (Opening("o1", "w1", 1.0, 0.9, "door"),))
        result = validate_edited_candidate(_req(geom))
        assert result.passed is False
        assert any(d.code == "ROOM_OVERLAP" for d in result.diagnostics)

    def test_partially_overlapping_rooms_fail(self):
        """Partial overlap detected via Shapely polygon intersection (not AABB heuristic)."""
        r1 = make_square_room("r1", "bedroom", 0.0, side=4.0)   # x=[0,4]
        r2 = make_square_room("r2", "kitchen", 2.0, side=4.0)   # x=[2,6] → overlap [2,4]
        geom = build_geometry((r1, r2), (make_wall("w1", 6.0),), ())
        result = validate_edited_candidate(_req(geom))
        assert result.passed is False
        assert any(d.code == "ROOM_OVERLAP" for d in result.diagnostics)

    def test_self_intersecting_positive_area_polygon_rejected(self):
        # Shoelace area is positive but the ring crosses itself.
        invalid_room = Room(
            room_id="r1",
            room_type="bedroom",
            polygon=Polygon2D(vertices=(
                Point2D(0, 0), Point2D(4, 0), Point2D(0, 4),
                Point2D(4, 4), Point2D(0, 2),
            )),
        )
        valid_room = make_square_room("r2", "kitchen", offset_x=8.0)
        geom = build_geometry((invalid_room, valid_room), (make_wall("w1"),), ())
        result = validate_edited_candidate(_req(geom))
        assert result.passed is False
        assert any(d.code == "ROOM_INVALID_POLYGON" for d in result.diagnostics)

    def test_non_overlapping_rooms_pass(self):
        """Well-separated rooms: Shapely intersection area ≈ 0 → no ROOM_OVERLAP."""
        geom = make_valid_geometry("cand-1")  # r1 at [0,4], r2 at [5,9]
        result = validate_edited_candidate(_req(geom))
        assert not any(d.code == "ROOM_OVERLAP" for d in result.diagnostics)


# ---------------------------------------------------------------------------
# Required rooms
# ---------------------------------------------------------------------------

class TestRequiredRooms:
    def test_missing_required_room_type_fails(self):
        r1 = make_square_room("r1", "bedroom", 0.0)
        geom = build_geometry((r1,), (make_wall("w1"),), (Opening("o1", "w1", 1.0, 0.9, "door"),))
        result = validate_edited_candidate(
            _req(geom, constraints={"required_room_types": ["bedroom", "kitchen"]})
        )
        assert result.passed is False
        assert any(d.code == "MISSING_REQUIRED_ROOM" for d in result.diagnostics)

    def test_all_required_rooms_present_passes(self):
        geom = make_valid_geometry("cand-1")  # has bedroom + kitchen
        result = validate_edited_candidate(
            _req(geom, constraints={"required_room_types": ["bedroom", "kitchen"]})
        )
        assert not any(d.code == "MISSING_REQUIRED_ROOM" for d in result.diagnostics)

    def test_missing_required_room_types_key_fails_closed(self):
        """Empty constraints dict (missing key) must produce CRITICAL, not pass."""
        geom = make_valid_geometry("cand-1")
        result = validate_edited_candidate(_req(geom, constraints={}))
        assert result.passed is False
        assert any(d.code == "MISSING_CONSTRAINT_REQUIRED_ROOMS" for d in result.diagnostics)

    def test_empty_required_room_list_passes(self):
        """Explicitly empty required_room_types [] means no rooms are required."""
        geom = make_valid_geometry("cand-1")
        result = validate_edited_candidate(_req(geom, constraints={"required_room_types": []}))
        assert not any(d.code == "MISSING_REQUIRED_ROOM" for d in result.diagnostics)
        assert not any(d.code == "MISSING_CONSTRAINT_REQUIRED_ROOMS" for d in result.diagnostics)


# ---------------------------------------------------------------------------
# Hash mismatch / structural invalidity
# ---------------------------------------------------------------------------

class TestStructuralInvalidity:
    def test_wrong_geometry_hash_raises_setup_error(self):
        geom = make_valid_geometry("cand-1")
        req = EditedValidationRequest(
            candidate_id="cand-1",
            geometry=geom,
            geometry_hash="a" * 64,   # valid length, wrong value
            land_revision=make_land_rev(),
            requirements_revision=make_req_rev(),
            constraints=DEFAULT_CONSTRAINTS,
        )
        with pytest.raises(ValidationSetupError, match="hash"):
            validate_edited_candidate(req)

    def test_non_dict_constraints_raises_setup_error(self):
        geom = make_valid_geometry("cand-1")
        req = EditedValidationRequest(
            candidate_id="cand-1",
            geometry=geom,
            geometry_hash=geom.geometry_hash,
            land_revision=make_land_rev(),
            requirements_revision=make_req_rev(),
            constraints=None,
        )
        with pytest.raises(ValidationSetupError, match="constraints"):
            validate_edited_candidate(req)

    def test_candidate_id_mismatch_raises_setup_error(self):
        geom = make_valid_geometry("cand-1")
        req = EditedValidationRequest(
            candidate_id="cand-other",
            geometry=geom,
            geometry_hash=geom.geometry_hash,
            land_revision=make_land_rev(),
            requirements_revision=make_req_rev(),
            constraints=DEFAULT_CONSTRAINTS,
        )
        with pytest.raises(ValidationSetupError, match="candidate_id"):
            validate_edited_candidate(req)

    def test_list_constraints_raises_setup_error(self):
        geom = make_valid_geometry("cand-1")
        req = EditedValidationRequest(
            candidate_id="cand-1",
            geometry=geom,
            geometry_hash=geom.geometry_hash,
            land_revision=make_land_rev(),
            requirements_revision=make_req_rev(),
            constraints=["bedroom"],  # wrong type
        )
        with pytest.raises(ValidationSetupError, match="constraints"):
            validate_edited_candidate(req)
