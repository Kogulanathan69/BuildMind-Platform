"""Tests for extended room types, standalone feasibility, and multi-floor generation/validation."""
from uuid import uuid4

from app.internal.generation import ExtendedGenerationRunRequest, run_generation
from app.internal.land import LandFeasibilityRequest, assess_land_feasibility
from app.internal.plan_validation import PlanValidationRequest, validate_plan


def _parcel(width: float = 16.0, depth: float = 16.0) -> dict:
    return {
        "schemaVersion": "metric-land/0.1-draft",
        "coordinateSystem": {
            "type": "localCartesian",
            "unit": "m",
            "origin": {"x": 0.0, "y": 0.0},
            "xDirection": "right",
            "yDirection": "up",
        },
        "boundary": {
            "exterior": [
                {"x": 0.0, "y": 0.0},
                {"x": width, "y": 0.0},
                {"x": width, "y": depth},
                {"x": 0.0, "y": depth},
                {"x": 0.0, "y": 0.0},
            ],
            "holes": [],
        },
    }


def _evidence() -> dict:
    reviewer = str(uuid4())
    return {
        "status": "REVIEWED",
        "ruleSetVersion": "synthetic-captain-v1",
        "constraints": [
            {
                "ruleId": f"syn-{i}",
                "type": "setback",
                "source": {
                    "sourceVersion": "v2",
                    "sourceLocator": f"loc/{i}",
                    "jurisdiction": "Synthetic fixture only",
                },
                "parcelEdgeIndex": i,
                "distanceM": 1.0,
                "applicability": {"status": "APPLICABLE", "basis": "Synthetic"},
                "reviewedBy": reviewer,
                "reviewReference": "synthetic-fixture-not-reviewed",
            }
            for i in range(4)
        ],
        "gaps": [],
    }


def _slot(room_type: str, w: float, d: float, level: int = 0) -> dict:
    return {
        "slotId": str(uuid4()),
        "roomType": room_type,
        "dimensions": {"minWidthM": w, "minDepthM": d},
        "floorLevel": level,
    }


def test_extended_room_types_generate_and_validate() -> None:
    pid, lid, rid = str(uuid4()), str(uuid4()), str(uuid4())
    land = _parcel(18.0, 16.0)
    rooms = [
        _slot("livingRoom", 4.0, 3.0),
        _slot("diningRoom", 3.0, 2.8),
        _slot("kitchen", 2.5, 2.5),
        _slot("study", 2.4, 2.4),
        _slot("bedroom", 3.0, 3.0),
        _slot("bathroom", 2.0, 2.0),
    ]
    req = ExtendedGenerationRunRequest.model_validate({
        "schemaVersion": "captain-generation-run/2",
        "input": {
            "schemaVersion": "m6-generation-input/0.1-draft",
            "projectId": pid,
            "landRevisionId": lid,
            "requirementsRevisionId": rid,
            "land": land,
            "floorCount": 1,
            "roomProgram": {"level": 0, "catalogueVersion": "residential-v2", "rooms": rooms},
            "adjacencyPreferences": [],
            "regulatoryEvidence": _evidence(),
            "seed": 1,
        },
        "syntheticReviewedSetbacks": True,
    })
    res = run_generation(req)
    assert res["outcome"] == "SUCCESS"
    assert len(res["alternatives"]) == 3
    room_types = {r["type"] for r in res["alternatives"][0]["geometry"]["floors"][0]["rooms"]}
    assert {"diningRoom", "study"}.issubset(room_types)

    val = validate_plan(PlanValidationRequest.model_validate({
        "schemaVersion": "captain-plan-validation/1",
        "projectId": pid,
        "landRevisionId": lid,
        "land": land,
        "setbackDistancesM": [1.0, 1.0, 1.0, 1.0],
        "expectedRoomCounts": {"livingRoom": 1, "diningRoom": 1, "kitchen": 1, "study": 1, "bedroom": 1, "bathroom": 1},
        "geometry": res["alternatives"][0]["geometry"],
    }))
    assert val["geometryValid"] is True
    assert val["requirementsMatch"] is True


def test_multifloor_generation_and_validation() -> None:
    pid, lid, rid = str(uuid4()), str(uuid4()), str(uuid4())
    land = _parcel(18.0, 16.0)
    rooms = [
        _slot("livingRoom", 4.0, 3.0, 0),
        _slot("kitchen", 2.5, 2.5, 0),
        _slot("bathroom", 2.0, 2.0, 0),
        _slot("staircase", 2.4, 2.4, 0),
        _slot("bedroom", 3.0, 3.0, 1),
        _slot("study", 2.4, 2.4, 1),
        _slot("bathroom", 2.0, 2.0, 1),
        _slot("staircase", 2.4, 2.4, 1),
    ]
    req = ExtendedGenerationRunRequest.model_validate({
        "schemaVersion": "captain-generation-run/2",
        "input": {
            "schemaVersion": "m6-generation-input/0.1-draft",
            "projectId": pid,
            "landRevisionId": lid,
            "requirementsRevisionId": rid,
            "land": land,
            "floorCount": 2,
            "roomProgram": {"level": 0, "catalogueVersion": "residential-v2", "rooms": rooms},
            "adjacencyPreferences": [],
            "regulatoryEvidence": _evidence(),
            "seed": 2,
        },
        "syntheticReviewedSetbacks": True,
    })
    res = run_generation(req)
    assert res["outcome"] == "SUCCESS"
    geom = res["alternatives"][0]["geometry"]
    assert [f["level"] for f in geom["floors"]] == [0, 1]

    val = validate_plan(PlanValidationRequest.model_validate({
        "schemaVersion": "captain-plan-validation/1",
        "projectId": pid,
        "landRevisionId": lid,
        "land": land,
        "setbackDistancesM": [1.0, 1.0, 1.0, 1.0],
        "expectedRoomCounts": {"livingRoom": 1, "kitchen": 1, "bedroom": 1, "study": 1, "bathroom": 2},
        "geometry": geom,
    }))
    assert val["geometryValid"] is True
    assert val["requirementsMatch"] is True
    assert all(d["code"] != "STAIRCASE_ALIGNMENT_MISSING" for d in val["diagnostics"])


def test_standalone_land_feasibility() -> None:
    req = LandFeasibilityRequest.model_validate({
        "schemaVersion": "captain-land-feasibility/1",
        "projectId": str(uuid4()),
        "landRevisionId": str(uuid4()),
        "requirementsRevisionId": str(uuid4()),
        "land": _parcel(16.0, 16.0),
        "roomProgram": {
            "level": 0,
            "floorCount": 1,
            "catalogueVersion": "residential-v2",
            "rooms": [_slot("livingRoom", 4.0, 3.0), _slot("garage", 3.0, 5.0)],
        },
        "regulatoryEvidence": _evidence(),
        "syntheticReviewedSetbacks": True,
    })
    feasible = assess_land_feasibility(req)
    assert feasible["status"] == "FEASIBLE"
    assert feasible["requiredAreaM2"] == 27.0

    tiny = LandFeasibilityRequest.model_validate({
        "schemaVersion": "captain-land-feasibility/1",
        "projectId": str(uuid4()),
        "landRevisionId": str(uuid4()),
        "requirementsRevisionId": str(uuid4()),
        "land": _parcel(4.0, 4.0),
        "roomProgram": {
            "level": 0,
            "floorCount": 1,
            "catalogueVersion": "residential-v2",
            "rooms": [_slot("livingRoom", 4.0, 3.0), _slot("garage", 3.0, 5.0)],
        },
        "regulatoryEvidence": _evidence(),
        "syntheticReviewedSetbacks": True,
    })
    infeasible = assess_land_feasibility(tiny)
    assert infeasible["status"] == "INFEASIBLE"
