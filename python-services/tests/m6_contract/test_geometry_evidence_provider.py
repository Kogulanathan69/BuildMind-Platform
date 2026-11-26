from copy import deepcopy
from datetime import datetime, timezone
import json
from pathlib import Path
from uuid import UUID, uuid4

from shapely.geometry import Polygon

from app.validation.evidence_provider import (
    PROVENANCE,
    ResolvedConfirmedLand,
    ResolvedCandidateSnapshot,
    TrustedValidationDependencies,
    compute_validation_evidence,
)
from app.validation.geometry_hash import compute_geometry_hash


FIXTURE = Path(__file__).parents[1] / "m3_plan_contract" / "fixtures" / "advanced_geometry_cases.json"
NOW = datetime(2026, 11, 26, 3, 0, 0, 123456, tzinfo=timezone.utc)
VALIDATION_ID = UUID("10000000-0000-4000-8000-000000000099")


def _snapshot(*, plan=None, dependencies=None, geometry_hash=None) -> ResolvedCandidateSnapshot:
    plan = plan or json.loads(FIXTURE.read_text(encoding="utf-8"))["baseSharedWallPlan"]
    geometry_json = json.dumps(plan, ensure_ascii=False, separators=(",", ":"))
    return ResolvedCandidateSnapshot(
        project_id=UUID(plan["projectId"]),
        plan_id=UUID(plan["planId"]),
        candidate_id=uuid4(),
        land_revision_id=UUID(plan["landRevisionId"]),
        requirements_revision_id=UUID(plan["requirementsRevisionId"]),
        geometry_json=geometry_json,
        geometry_hash=geometry_hash or compute_geometry_hash(geometry_json),
        coordinate_frame_id="synthetic-frame-v1",
        confirmed_land=ResolvedConfirmedLand(
            UUID(plan["projectId"]), UUID(plan["landRevisionId"]), "synthetic-frame-v1",
            "sha256:" + "b" * 64,
            Polygon([(-1, -1), (9, -1), (9, 4), (-1, 4)]), True,
        ),
        dependencies=dependencies or TrustedValidationDependencies(True, "REVIEWED", "synthetic-rules-v1"),
    )


def _evidence(snapshot):
    return compute_validation_evidence(snapshot, clock=lambda: NOW, id_factory=lambda: VALIDATION_ID)


def test_computes_bound_evidence_from_exact_server_snapshot() -> None:
    snapshot = _snapshot()
    result = _evidence(snapshot)
    assert result.validationId == VALIDATION_ID
    assert result.projectId == snapshot.project_id
    assert result.planId == snapshot.plan_id
    assert result.candidateId == snapshot.candidate_id
    assert result.geometryHash == snapshot.geometry_hash
    assert result.coordinateFrameId == snapshot.coordinate_frame_id
    assert result.confirmedLandGeometryHash == snapshot.confirmed_land.geometry_hash
    assert result.geometryValid is True
    assert result.requirementsMatch is True
    assert result.hasBlockingIssues is False
    assert result.validationIssueCodes == []
    assert result.provenance == PROVENANCE
    assert result.freshnessPolicyVersion is None and result.freshUntilUtc is None
    assert result.validatedAtUtc == NOW


def test_hash_mismatch_fails_closed() -> None:
    result = _evidence(_snapshot(geometry_hash="sha256:" + "0" * 64))
    assert result.geometryValid is False
    assert result.hasBlockingIssues is True
    assert "GEOMETRY_HASH_MISMATCH" in result.validationIssueCodes


def test_wrong_revision_binding_fails_closed() -> None:
    snapshot = _snapshot()
    changed = ResolvedCandidateSnapshot(
        **{**snapshot.__dict__, "land_revision_id": uuid4()}
    )
    result = _evidence(changed)
    assert result.geometryValid is False
    assert "GEOMETRY_BINDING_MISMATCH" in result.validationIssueCodes


def test_overlapping_openings_are_detected() -> None:
    data = json.loads(FIXTURE.read_text(encoding="utf-8"))["baseSharedWallPlan"]
    opening = deepcopy(data["floors"][0]["openings"][0])
    opening["id"] = str(uuid4())
    opening["offset"] += 0.1
    data["floors"][0]["openings"].append(opening)
    result = _evidence(_snapshot(plan=data))
    assert result.geometryValid is False
    assert "OPENINGS_OVERLAP" in result.validationIssueCodes


def test_room_interior_overlap_is_detected() -> None:
    data = json.loads(FIXTURE.read_text(encoding="utf-8"))["baseSharedWallPlan"]
    data["floors"][0]["rooms"][1]["polygon"] = [
        {"x": 3, "y": 0}, {"x": 7, "y": 0}, {"x": 7, "y": 3},
        {"x": 3, "y": 3}, {"x": 3, "y": 0},
    ]
    result = _evidence(_snapshot(plan=data))
    assert result.geometryValid is False
    assert "ROOM_INTERIORS_OVERLAP" in result.validationIssueCodes


def test_room_wall_must_lie_on_room_boundary() -> None:
    data = json.loads(FIXTURE.read_text(encoding="utf-8"))["baseSharedWallPlan"]
    data["floors"][0]["walls"][0]["start"]["y"] = 0.25
    data["floors"][0]["walls"][0]["end"]["y"] = 0.25
    result = _evidence(_snapshot(plan=data))
    assert result.geometryValid is False
    assert "ROOM_WALL_TOPOLOGY_INVALID" in result.validationIssueCodes


def test_room_walls_must_cover_complete_boundary() -> None:
    data = json.loads(FIXTURE.read_text(encoding="utf-8"))["baseSharedWallPlan"]
    data["floors"][0]["rooms"][0]["wallIds"].pop()
    result = _evidence(_snapshot(plan=data))
    assert result.geometryValid is False
    assert "ROOM_WALL_COVERAGE_INCOMPLETE" in result.validationIssueCodes


def test_self_intersecting_room_polygon_is_rejected() -> None:
    data = json.loads(FIXTURE.read_text(encoding="utf-8"))["baseSharedWallPlan"]
    data["floors"][0]["rooms"][0]["polygon"] = [
        {"x": 0, "y": 0}, {"x": 4, "y": 3}, {"x": 4, "y": 0},
        {"x": 0, "y": 3}, {"x": 0, "y": 0},
    ]
    result = _evidence(_snapshot(plan=data))
    assert result.geometryValid is False
    assert "ROOM_POLYGON_INVALID" in result.validationIssueCodes


def test_unavailable_authorities_never_become_success() -> None:
    dependencies = TrustedValidationDependencies(False, "MISSING", None)
    result = _evidence(_snapshot(dependencies=dependencies))
    assert result.geometryValid is True
    assert result.requirementsMatch is False
    assert result.hasBlockingIssues is True
    assert result.validationIssueCodes == [
        "REQUIREMENTS_NOT_SATISFIED", "REGULATORY_EVIDENCE_INCOMPLETE"
    ]


def test_missing_confirmed_land_evidence_fails_closed() -> None:
    snapshot = _snapshot()
    result = _evidence(ResolvedCandidateSnapshot(**{**snapshot.__dict__, "confirmed_land": None}))
    assert result.geometryValid is False
    assert "CONFIRMED_LAND_EVIDENCE_UNAVAILABLE" in result.validationIssueCodes


def test_building_crossing_confirmed_land_fails_closed() -> None:
    snapshot = _snapshot()
    narrow = ResolvedConfirmedLand(
        snapshot.project_id, snapshot.land_revision_id, snapshot.coordinate_frame_id,
        snapshot.confirmed_land.geometry_hash,
        Polygon([(0, 0), (5, 0), (5, 3), (0, 3)]), True,
    )
    result = _evidence(ResolvedCandidateSnapshot(**{**snapshot.__dict__, "confirmed_land": narrow}))
    assert result.geometryValid is False
    assert "BUILDING_CROSSES_PARCEL_BOUNDARY" in result.validationIssueCodes
