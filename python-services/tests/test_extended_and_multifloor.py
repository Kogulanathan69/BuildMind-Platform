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


def test_generated_plan_neighbor_adjustment_avoids_overlap_on_per_room_walls() -> None:
    from app.plan_editor.operations import apply_command
    from app.plan_editor.schemas import PlanEditCommand, PlanGeometry

    pid, lid, rid = str(uuid4()), str(uuid4()), str(uuid4())
    land = _parcel(16.0, 14.0)
    req = ExtendedGenerationRunRequest.model_validate({
        "schemaVersion": "captain-generation-run/2",
        "input": {
            "schemaVersion": "m6-generation-input/0.1-draft",
            "projectId": pid,
            "landRevisionId": lid,
            "requirementsRevisionId": rid,
            "land": land,
            "floorCount": 1,
            "roomProgram": {
                "level": 0,
                "catalogueVersion": "residential-v2",
                "rooms": [
                    _slot("livingRoom", 4.0, 3.0),
                    _slot("kitchen", 2.5, 2.5),
                    _slot("bedroom", 3.0, 3.0),
                    _slot("bathroom", 2.0, 2.0),
                ],
            },
            "adjacencyPreferences": [],
            "regulatoryEvidence": _evidence(),
            "seed": 5,
        },
        "syntheticReviewedSetbacks": True,
    })
    res = run_generation(req)
    assert res["outcome"] == "SUCCESS"
    geom = PlanGeometry.model_validate(res["alternatives"][0]["geometry"])
    floor = geom.floors[0]

    # Pick a room that touches another room along a shared boundary edge.
    def _bounds(rm):
        xs = [p.x for p in rm.polygon]
        ys = [p.y for p in rm.polygon]
        return min(xs), min(ys), max(xs), max(ys)

    chosen = None
    delta = None
    for alt in res["alternatives"]:
        candidate_geom = PlanGeometry.model_validate(alt["geometry"])
        fl = candidate_geom.floors[0]
        for room in fl.rooms:
            rx0, ry0, rx1, ry1 = _bounds(room)
            for other in fl.rooms:
                if other.id == room.id:
                    continue
                ox0, oy0, ox1, oy1 = _bounds(other)
                if abs(ox0 - rx1) <= 1e-6 and min(oy1, ry1) - max(oy0, ry0) > 0.2 and (ox1 - ox0) >= 1.5:
                    geom, floor, chosen, delta = candidate_geom, fl, room, (0.5, 0.0)
                    break
                if abs(oy0 - ry1) <= 1e-6 and min(ox1, rx1) - max(ox0, rx0) > 0.2 and (oy1 - oy0) >= 1.5:
                    geom, floor, chosen, delta = candidate_geom, fl, room, (0.0, 0.5)
                    break
            if chosen is not None:
                break
        if chosen is not None:
            break
    assert chosen is not None and delta is not None

    candidate, changed = apply_command(
        geom,
        PlanEditCommand(
            commandId=uuid4(),
            commandType="moveRoom",
            floorId=floor.id,
            targetId=chosen.id,
            payload={"deltaX": delta[0], "deltaY": delta[1], "neighborPolicy": "adjustAdjacent"},
        ),
    )
    assert len(changed) > 5  # target room + adjacent neighbor + their walls
    val = validate_plan(PlanValidationRequest.model_validate({
        "schemaVersion": "captain-plan-validation/1",
        "projectId": pid,
        "landRevisionId": lid,
        "land": land,
        "setbackDistancesM": [1.0, 1.0, 1.0, 1.0],
        "expectedRoomCounts": {"livingRoom": 1, "kitchen": 1, "bedroom": 1, "bathroom": 1},
        "geometry": candidate.model_dump(mode="json"),
    }))
    assert all(d["code"] != "ROOMS_OVERLAP" for d in val["diagnostics"])


def test_multifloor_impossible_upper_floor_reports_upper_floor_unsatisfiable() -> None:
    pid, lid, rid = str(uuid4()), str(uuid4()), str(uuid4())
    land = _parcel(10.0, 10.0)  # 8x8 buildable fits sparse ground floor, fails huge upper floor
    req = ExtendedGenerationRunRequest.model_validate({
        "schemaVersion": "captain-generation-run/2",
        "input": {
            "schemaVersion": "m6-generation-input/0.1-draft",
            "projectId": pid,
            "landRevisionId": lid,
            "requirementsRevisionId": rid,
            "land": land,
            "floorCount": 2,
            "roomProgram": {
                "level": 0,
                "catalogueVersion": "residential-v2",
                "rooms": [
                    _slot("livingRoom", 3.5, 3.0, 0),
                    _slot("staircase", 2.4, 2.4, 0),
                    _slot("bedroom", 4.5, 4.5, 1),
                    _slot("bedroom", 4.5, 4.5, 1),
                    _slot("bedroom", 4.5, 4.5, 1),
                    _slot("staircase", 2.4, 2.4, 1),
                ],
            },
            "adjacencyPreferences": [],
            "regulatoryEvidence": _evidence(),
            "seed": 3,
        },
        "syntheticReviewedSetbacks": True,
    })
    res = run_generation(req)
    assert res["outcome"] == "INFEASIBLE"
    assert res["reasonCode"] == "UPPER_FLOOR_LAYOUT_UNSATISFIABLE"
