"""D05→D06 comparison-only contract tests; no trusted selection or persistence."""
from __future__ import annotations

from copy import deepcopy
from hashlib import sha256
from types import SimpleNamespace
from uuid import UUID

import pytest

from app.plan_editor.schemas.geometry import (
    DRAFT_SCHEMA_VERSION,
    CoordinatePoint,
    CoordinateSystem,
    Floor,
    PlanGeometry,
    Room,
    Wall,
)
from app.plans.d06.contracts import JobRef
from app.plans.d06.d05_comparison_bridge import (
    D05ComparisonBridgeError,
    compare_d05_generation_result,
)

PROJECT = UUID("20000000-0000-4000-8000-000000000001")
LAND = UUID("20000000-0000-4000-8000-000000000002")
REQUIREMENTS = UUID("20000000-0000-4000-8000-000000000003")


def _alternative(i: int):
    plan_id = UUID(int=1000 + i)
    room_id = UUID(int=2000 + i)
    wall_ids = [UUID(int=3000 + i * 10 + x) for x in range(4)]
    x = float(i * 10)
    square = [
        CoordinatePoint(x=x, y=0),
        CoordinatePoint(x=x+2, y=0),
        CoordinatePoint(x=x+2, y=2),
        CoordinatePoint(x=x, y=2),
        CoordinatePoint(x=x, y=0),
    ]
    walls = [
        Wall(id=wall_ids[j], start=square[j], end=square[j+1], thickness=0.15)
        for j in range(4)
    ]
    geom = PlanGeometry(
        schemaVersion=DRAFT_SCHEMA_VERSION,
        projectId=PROJECT,
        planId=plan_id,
        landRevisionId=LAND,
        requirementsRevisionId=REQUIREMENTS,
        coordinateSystem=CoordinateSystem(
            type="localCartesian", unit="m", origin=CoordinatePoint(x=0, y=0),
            xDirection="right", yDirection="up",
        ),
        floors=[Floor(
            id=UUID(int=4000 + i), level=0,
            rooms=[Room(id=room_id, name="Bedroom", type="bedroom", polygon=square, wallIds=wall_ids)],
            walls=walls,
            openings=[],
        )],
    )
    digest = sha256(geom.model_dump_json().encode("utf-8")).hexdigest()
    binding = dict(projectId=PROJECT, landRevisionId=LAND, requirementsRevisionId=REQUIREMENTS)
    validation = SimpleNamespace(
        **binding, candidateId=plan_id, geometryHash=digest, hasBlockingIssues=False,
    )
    return SimpleNamespace(
        **binding,
        alternativeId=UUID(int=5000 + i),
        geometry=geom,
        validation=validation,
        metrics=SimpleNamespace(roomCount=1, floorAreaM2=4.0),
    )


@pytest.fixture
def sample():
    result = SimpleNamespace(
        projectId=PROJECT,
        landRevisionId=LAND,
        requirementsRevisionId=REQUIREMENTS,
        outcome="SUCCESS",
        alternatives=[_alternative(i) for i in range(3)],
    )
    job = JobRef(job_id="test-job", project_id=str(PROJECT), state="SUCCEEDED")
    return job, result


def test_three_real_geometry_summaries_without_promoting_evidence(sample):
    job, result = sample
    view = compare_d05_generation_result(job, result)
    assert view.job_id == "test-job"
    assert view.project_id == str(PROJECT)
    assert view.land_revision_id == str(LAND)
    assert view.requirements_revision_id == str(REQUIREMENTS)
    assert len(view.alternatives) == 3
    assert {a.alternative_id for a in view.alternatives} == {
        str(a.alternativeId) for a in result.alternatives
    }
    assert all(a.metrics.room_count == 1 for a in view.alternatives)
    assert all(a.metrics.supported_area_m2 == 4.0 for a in view.alternatives)
    assert all(len(a.d05_geometry_json_sha256) == 64 for a in view.alternatives)
    assert all(a.d06_projection_hash.startswith("sha256:") for a in view.alternatives)
    assert not hasattr(view.alternatives[0], "validation_evidence")
    assert not hasattr(view.alternatives[0], "geometry")


def test_rejects_incomplete_or_failed_generation(sample):
    job, result = sample
    result.outcome = "FAILED"
    with pytest.raises(D05ComparisonBridgeError, match="three successful"):
        compare_d05_generation_result(job, result)


def test_rejects_wrong_job_state(sample):
    _, result = sample
    with pytest.raises(D05ComparisonBridgeError, match="SUCCEEDED"):
        compare_d05_generation_result(JobRef("job", str(PROJECT), "FAILED"), result)


def test_rejects_wrong_project_binding(sample):
    _, result = sample
    with pytest.raises(D05ComparisonBridgeError, match="project mismatch"):
        compare_d05_generation_result(JobRef("job", str(UUID(int=999)), "SUCCEEDED"), result)


def test_rejects_modified_geometry_without_corresponding_hash(sample):
    job, result = sample
    geom = result.alternatives[0].geometry
    geom.floors[0].walls[0].thickness = 0.3
    with pytest.raises(D05ComparisonBridgeError, match="original geometry hash mismatch"):
        compare_d05_generation_result(job, result)


def test_rejects_revision_mismatch(sample):
    job, result = sample
    result.alternatives[0].validation.requirementsRevisionId = UUID(int=6000)
    with pytest.raises(D05ComparisonBridgeError, match="revision mismatch"):
        compare_d05_generation_result(job, result)


def test_rejects_wrong_candidate_identity(sample):
    job, result = sample
    result.alternatives[0].validation.candidateId = UUID(int=7000)
    with pytest.raises(D05ComparisonBridgeError, match="does not refer"):
        compare_d05_generation_result(job, result)


def test_rejects_reported_room_count_mismatch(sample):
    job, result = sample
    result.alternatives[0].metrics.roomCount = 20
    with pytest.raises(D05ComparisonBridgeError, match="room count mismatch"):
        compare_d05_generation_result(job, result)


def test_rejects_reported_area_mismatch(sample):
    job, result = sample
    result.alternatives[0].metrics.floorAreaM2 = 200.0
    with pytest.raises(D05ComparisonBridgeError, match="area mismatch"):
        compare_d05_generation_result(job, result)


def test_rejects_multifloor_data_that_d06_would_drop(sample):
    job, result = sample
    alt = result.alternatives[0]
    alt.geometry.floors.append(deepcopy(alt.geometry.floors[0]))
    alt.validation.geometryHash = sha256(alt.geometry.model_dump_json().encode("utf-8")).hexdigest()
    with pytest.raises(D05ComparisonBridgeError, match="one level-0"):
        compare_d05_generation_result(job, result)


def test_rejects_reused_candidate_plan_ids(sample):
    job, result = sample
    alt = result.alternatives[1]
    alt.geometry.planId = result.alternatives[0].geometry.planId
    alt.validation.candidateId = alt.geometry.planId
    alt.validation.geometryHash = sha256(alt.geometry.model_dump_json().encode("utf-8")).hexdigest()
    with pytest.raises(D05ComparisonBridgeError, match="Duplicate"):
        compare_d05_generation_result(job, result)
