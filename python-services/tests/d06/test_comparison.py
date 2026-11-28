"""
D06-A: Alternative Comparison tests — ISOLATED
Covers: valid comparison, geometry-derived measurements, duplicate IDs,
        invalid geometry, missing geometry, irregular polygons,
        empty candidate list, candidate ID mismatch.

Updated in audit pass 2026-11-26 to use new helpers API.
"""
from __future__ import annotations

import math
import pytest

from app.plans.d06.comparison import (
    ComparisonError,
    DuplicateAlternativeError,
    MalformedGeometryError,
    compare_alternatives,
)
from app.plans.d06.contracts import (
    CandidateGeometry,
    ComparisonRequest,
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
    make_job_ref,
    make_land_rev,
    make_project_ref,
    make_square_room,
    make_valid_geometry,
    make_valid_geometry_with_rooms,
    make_wall,
)


def _make_request(candidate_ids, job_id="job-1", project_id="proj-1"):
    return ComparisonRequest(
        job_ref=make_job_ref(job_id=job_id, project_id=project_id),
        project_ref=make_project_ref(project_id=project_id),
        candidate_ids=candidate_ids,
        revision_ref=make_land_rev(),
    )


# ---------------------------------------------------------------------------
# Valid comparison
# ---------------------------------------------------------------------------

class TestValidComparison:
    def test_single_valid_candidate_returns_metrics(self):
        geom = make_valid_geometry("cand-1")
        req = _make_request(["cand-1"])
        result = compare_alternatives(req, {"cand-1": geom})
        assert len(result.metrics) == 1
        m = result.metrics[0]
        assert m.candidate_id == "cand-1"
        assert m.room_count == 2
        assert m.geometry_hash == geom.geometry_hash
        assert len(result.errors) == 0

    def test_supported_area_derived_from_actual_polygon(self):
        """supported_area_m2 must equal actual shoelace area, not a fabricated value."""
        geom = make_valid_geometry("cand-A")
        # Each room is 4×4 = 16 m², 2 rooms → 32 m²
        req = _make_request(["cand-A"])
        result = compare_alternatives(req, {"cand-A": geom})
        m = result.metrics[0]
        assert abs(m.supported_area_m2 - 32.0) < 1e-6, (
            f"Expected supported_area=32.0, got {m.supported_area_m2}"
        )

    def test_total_floor_area_equals_supported_area_prototype(self):
        """In prototype, total_floor_area == supported_area (documented limitation)."""
        geom = make_valid_geometry("cand-1")
        req = _make_request(["cand-1"])
        result = compare_alternatives(req, {"cand-1": geom})
        m = result.metrics[0]
        assert m.total_floor_area_m2 == m.supported_area_m2

    def test_irregular_triangle_room_area_correct(self):
        """Right triangle 3×4 → area = 6.0 m²."""
        tri_verts = (Point2D(0, 0), Point2D(3, 0), Point2D(0, 4))
        tri_room = Room("r1", "lounge", Polygon2D(vertices=tri_verts))
        kitchen = make_square_room("r2", "kitchen", offset_x=5.0, side=2.0)
        walls = (make_wall("w1", length=5.0),)
        openings = ()
        geom = build_geometry((tri_room, kitchen), walls, openings, "cand-tri")
        req = _make_request(["cand-tri"])
        result = compare_alternatives(req, {"cand-tri": geom})
        m = result.metrics[0]
        assert abs(m.supported_area_m2 - 10.0) < 1e-6, (
            f"Expected 6+4=10.0, got {m.supported_area_m2}"
        )

    def test_multiple_candidates(self):
        g1 = make_valid_geometry("cand-1")
        g2 = make_valid_geometry("cand-2")
        req = _make_request(["cand-1", "cand-2"])
        result = compare_alternatives(req, {"cand-1": g1, "cand-2": g2})
        assert len(result.metrics) == 2
        ids = {m.candidate_id for m in result.metrics}
        assert ids == {"cand-1", "cand-2"}

    def test_room_breakdown_counts_and_types(self):
        geom = make_valid_geometry("cand-1")
        req = _make_request(["cand-1"])
        result = compare_alternatives(req, {"cand-1": geom})
        m = result.metrics[0]
        types = {rb.room_type: rb for rb in m.room_breakdown}
        assert "bedroom" in types
        assert "kitchen" in types
        assert types["bedroom"].count == 1
        assert types["kitchen"].count == 1
        assert abs(types["bedroom"].total_area_m2 - 16.0) < 1e-4
        assert abs(types["kitchen"].total_area_m2 - 16.0) < 1e-4

    def test_room_breakdown_multiple_rooms_same_type(self):
        geom = make_valid_geometry_with_rooms("cand-x", [
            ("r1", "bedroom", 0.0, 3.0),
            ("r2", "bedroom", 4.0, 3.0),
            ("r3", "kitchen", 8.0, 3.0),
        ])
        req = _make_request(["cand-x"])
        result = compare_alternatives(req, {"cand-x": geom})
        m = result.metrics[0]
        types = {rb.room_type: rb for rb in m.room_breakdown}
        assert types["bedroom"].count == 2
        assert abs(types["bedroom"].total_area_m2 - 18.0) < 1e-4  # 2 × 3×3

    def test_job_id_preserved_in_result(self):
        geom = make_valid_geometry("cand-1")
        result = compare_alternatives(_make_request(["cand-1"], job_id="job-XYZ"), {"cand-1": geom})
        assert result.job_id == "job-XYZ"

    def test_project_id_preserved_in_result(self):
        geom = make_valid_geometry("cand-1")
        result = compare_alternatives(_make_request(["cand-1"], project_id="proj-ABC"), {"cand-1": geom})
        assert result.project_id == "proj-ABC"

    def test_geometry_hash_preserved_in_metrics(self):
        geom = make_valid_geometry("cand-1")
        result = compare_alternatives(_make_request(["cand-1"]), {"cand-1": geom})
        assert result.metrics[0].geometry_hash == geom.geometry_hash

    def test_deterministic_on_repeated_calls(self):
        geom = make_valid_geometry("cand-1")
        req = _make_request(["cand-1"])
        r1 = compare_alternatives(req, {"cand-1": geom})
        r2 = compare_alternatives(req, {"cand-1": geom})
        assert r1.metrics[0].supported_area_m2 == r2.metrics[0].supported_area_m2
        assert r1.metrics[0].geometry_hash == r2.metrics[0].geometry_hash

    def test_empty_candidate_list_returns_empty_result(self):
        req = _make_request([])
        result = compare_alternatives(req, {})
        assert result.metrics == []
        assert result.errors == []


# ---------------------------------------------------------------------------
# Duplicate candidate IDs
# ---------------------------------------------------------------------------

class TestDuplicateAlternativeIDs:
    def test_duplicate_in_request_raises(self):
        geom = make_valid_geometry("cand-1")
        with pytest.raises(DuplicateAlternativeError):
            compare_alternatives(_make_request(["cand-1", "cand-1"]), {"cand-1": geom})

    def test_three_candidates_one_duplicate_raises(self):
        with pytest.raises(DuplicateAlternativeError):
            compare_alternatives(_make_request(["a", "b", "a"]), {})


# ---------------------------------------------------------------------------
# Invalid / malformed geometry
# ---------------------------------------------------------------------------

class TestInvalidGeometry:
    def test_tampered_hash_causes_per_candidate_error(self):
        geom = make_valid_geometry("cand-1")
        bad_geom = CandidateGeometry(
            candidate_id=geom.candidate_id,
            rooms=geom.rooms,
            walls=geom.walls,
            openings=geom.openings,
            geometry_hash="deadbeef" * 8,
        )
        result = compare_alternatives(_make_request(["cand-1"]), {"cand-1": bad_geom})
        assert len(result.metrics) == 0
        assert len(result.errors) == 1
        assert "hash" in result.errors[0].lower()

    def test_candidate_id_mismatch_causes_per_candidate_error(self):
        geom = make_valid_geometry("cand-REAL")
        # Map "cand-1" → geometry with candidate_id="cand-REAL"
        result = compare_alternatives(_make_request(["cand-1"]), {"cand-1": geom})
        assert len(result.metrics) == 0
        assert any("mismatch" in e.lower() for e in result.errors)

    def test_duplicate_room_ids_in_geometry_rejected_at_construction(self):
        """CandidateGeometry.__post_init__ must catch duplicate room IDs."""
        r1 = make_square_room("r1", "bedroom", 0.0)
        r2 = make_square_room("r1", "kitchen", 5.0)  # same room_id!
        with pytest.raises(ValueError, match="duplicate room_id"):
            build_geometry((r1, r2), (make_wall("w1"),), ())


# ---------------------------------------------------------------------------
# Missing geometry
# ---------------------------------------------------------------------------

class TestMissingGeometry:
    def test_missing_geometry_recorded_as_error(self):
        result = compare_alternatives(_make_request(["cand-missing"]), {})
        assert len(result.metrics) == 0
        assert any("cand-missing" in e for e in result.errors)

    def test_partial_missing_returns_valid_metrics_plus_error(self):
        geom = make_valid_geometry("cand-1")
        result = compare_alternatives(
            _make_request(["cand-1", "cand-missing"]),
            {"cand-1": geom},
        )
        assert len(result.metrics) == 1
        assert len(result.errors) == 1

    def test_max_candidates_exceeded_raises(self):
        with pytest.raises(ComparisonError, match="maximum"):
            compare_alternatives(_make_request([f"c-{i}" for i in range(21)]), {})
