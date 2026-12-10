"""
D06 Contracts tests — ISOLATED
Tests for data-class invariants in contracts.py:
  Point2D, Polygon2D, Room, WallSegment, Opening, CandidateGeometry,
  JobRef, RevisionRef, ActorContext, ValidationEvidence.
"""
from __future__ import annotations

import hashlib
import pytest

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
    ValidationEvidence,
    WallSegment,
    build_candidate_geometry,
    compute_geometry_hash,
)
from tests.d06.helpers import (
    build_geometry,
    make_square_room,
    make_valid_geometry,
    make_wall,
)


class TestPoint2D:
    def test_finite_coordinates_accepted(self):
        p = Point2D(1.0, 2.0)
        assert p.x == 1.0 and p.y == 2.0

    def test_nan_x_rejected(self):
        with pytest.raises(ValueError, match="finite"):
            Point2D(float("nan"), 0.0)

    def test_inf_y_rejected(self):
        with pytest.raises(ValueError, match="finite"):
            Point2D(0.0, float("inf"))

    def test_negative_inf_rejected(self):
        with pytest.raises(ValueError, match="finite"):
            Point2D(float("-inf"), 0.0)


class TestPolygon2D:
    def test_triangle_area_correct(self):
        # Right triangle: base=3, height=4 → area=6
        poly = Polygon2D((Point2D(0, 0), Point2D(3, 0), Point2D(0, 4)))
        assert abs(poly.area() - 6.0) < 1e-9

    def test_square_area_correct(self):
        poly = Polygon2D((Point2D(0,0), Point2D(2,0), Point2D(2,2), Point2D(0,2)))
        assert abs(poly.area() - 4.0) < 1e-9

    def test_collinear_polygon_area_zero(self):
        poly = Polygon2D((Point2D(0,0), Point2D(1,0), Point2D(2,0)))
        assert poly.area() == 0.0

    def test_fewer_than_3_vertices_rejected(self):
        with pytest.raises(ValueError, match="3 vertices"):
            Polygon2D((Point2D(0,0), Point2D(1,0)))

    def test_counterclockwise_same_area_as_clockwise(self):
        cw  = Polygon2D((Point2D(0,0), Point2D(2,0), Point2D(2,2), Point2D(0,2)))
        ccw = Polygon2D((Point2D(0,0), Point2D(0,2), Point2D(2,2), Point2D(2,0)))
        assert abs(cw.area() - ccw.area()) < 1e-9


class TestCandidateGeometry:
    def test_duplicate_room_ids_rejected(self):
        r1 = make_square_room("r1", "bedroom", 0.0)
        r2 = make_square_room("r1", "kitchen", 5.0)  # duplicate id
        with pytest.raises(ValueError, match="duplicate room_id"):
            build_geometry((r1, r2), (make_wall("w1"),), ())

    def test_duplicate_wall_ids_rejected(self):
        rooms = (make_square_room("r1", "bedroom"), make_square_room("r2", "kitchen", 5.0))
        w1a = make_wall("w1", length=4.0)
        w1b = make_wall("w1", length=5.0)  # duplicate id
        with pytest.raises(ValueError, match="duplicate wall_id"):
            build_geometry(rooms, (w1a, w1b), ())

    def test_duplicate_opening_ids_rejected(self):
        rooms = (make_square_room("r1", "bedroom"), make_square_room("r2", "kitchen", 5.0))
        wall = make_wall("w1", length=5.0)
        o1 = Opening("o1", "w1", 1.0, 0.9, "door")
        o2 = Opening("o1", "w1", 2.5, 0.9, "window")  # duplicate id
        with pytest.raises(ValueError, match="duplicate opening_id"):
            build_geometry(rooms, (wall,), (o1, o2))

    def test_empty_candidate_id_rejected(self):
        with pytest.raises(ValueError, match="candidate_id"):
            CandidateGeometry(
                candidate_id="",
                rooms=(),
                walls=(),
                openings=(),
                geometry_hash="a" * 64,
            )

    def test_empty_geometry_hash_rejected(self):
        with pytest.raises(ValueError, match="geometry_hash"):
            CandidateGeometry(
                candidate_id="cand-1",
                rooms=(),
                walls=(),
                openings=(),
                geometry_hash="",
            )

    def test_compute_geometry_hash_is_deterministic(self):
        geom = make_valid_geometry("cand-1")
        h1 = compute_geometry_hash(geom)
        h2 = compute_geometry_hash(geom)
        assert h1 == h2

    def test_different_geometries_have_different_hashes(self):
        g1 = make_valid_geometry("cand-1")
        g2 = build_geometry(
            (make_square_room("r1", "bedroom", 0.0, side=3.0),
             make_square_room("r2", "kitchen", 5.0)),
            (make_wall("w1"),), (),
            "cand-1",
        )
        assert compute_geometry_hash(g1) != compute_geometry_hash(g2)

    def test_build_candidate_geometry_hash_verified(self):
        geom = make_valid_geometry("cand-X")
        assert geom.geometry_hash == compute_geometry_hash(geom)


class TestJobRef:
    def test_empty_job_id_rejected(self):
        with pytest.raises(ValueError, match="job_id"):
            JobRef(job_id="", project_id="p1", state="SUCCEEDED")

    def test_empty_project_id_rejected(self):
        with pytest.raises(ValueError, match="project_id"):
            JobRef(job_id="j1", project_id="", state="SUCCEEDED")

    def test_completed_eligible(self):
        assert JobRef("j1", "p1", "SUCCEEDED").is_eligible_for_selection()

    def test_legacy_completed_state_not_eligible(self):
        # D05 exposes SUCCEEDED, never COMPLETED; reject the old prototype value.
        assert not JobRef("j1", "p1", "COMPLETED").is_eligible_for_selection()

    def test_running_not_eligible(self):
        assert not JobRef("j1", "p1", "RUNNING").is_eligible_for_selection()

    def test_failed_not_eligible(self):
        assert not JobRef("j1", "p1", "FAILED").is_eligible_for_selection()

    def test_pending_not_eligible(self):
        assert not JobRef("j1", "p1", "PENDING").is_eligible_for_selection()


class TestRevisionRef:
    def test_empty_revision_id_rejected(self):
        with pytest.raises(ValueError, match="revision_id"):
            RevisionRef(revision_id="", revision_type="land")

    def test_empty_revision_type_rejected(self):
        with pytest.raises(ValueError, match="revision_type"):
            RevisionRef(revision_id="rev-1", revision_type="")


class TestActorContext:
    def test_unverified_rejected(self):
        with pytest.raises(ValueError, match="is_verified"):
            ActorContext(owner_id="u1", is_verified=False)

    def test_empty_owner_id_rejected(self):
        with pytest.raises(ValueError, match="owner_id"):
            ActorContext(owner_id="", is_verified=True)


class TestValidationEvidence:
    def test_untrusted_rejected_at_construction(self):
        with pytest.raises(ValueError, match="trusted"):
            ValidationEvidence(
                evidence_id="ev1", candidate_id="c1",
                geometry_hash="a" * 64, passed=True,
                validator_version="v1", is_trusted=False,
            )

    def test_empty_geometry_hash_rejected(self):
        with pytest.raises(ValueError, match="geometry_hash"):
            ValidationEvidence(
                evidence_id="ev1", candidate_id="c1",
                geometry_hash="", passed=True,
                validator_version="v1", is_trusted=True,
            )

    def test_empty_evidence_id_rejected(self):
        with pytest.raises(ValueError, match="evidence_id"):
            ValidationEvidence(
                evidence_id="", candidate_id="c1",
                geometry_hash="a" * 64, passed=True,
                validator_version="v1", is_trusted=True,
            )

    def test_empty_candidate_id_rejected(self):
        with pytest.raises(ValueError, match="candidate_id"):
            ValidationEvidence(
                evidence_id="ev1", candidate_id="",
                geometry_hash="a" * 64, passed=True,
                validator_version="v1", is_trusted=True,
            )
