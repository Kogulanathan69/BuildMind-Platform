from uuid import uuid4

from app.internal.generation import ExtendedGenerationRunRequest, run_generation
from app.internal.land import LandFeasibilityRequest, assess_land_feasibility
from app.internal.plan_validation import PlanValidationRequest, validate_plan
from app.regulations import ApplicableRegulatoryConstraints, evaluate_plan_compliance


def _parcel(w: float, h: float) -> dict:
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
            "exterior": [{"x": 0.0, "y": 0.0}, {"x": w, "y": 0.0}, {"x": w, "y": h}, {"x": 0.0, "y": h}, {"x": 0.0, "y": 0.0}],
            "holes": [],
        },
    }


def _slot(room_type: str, w: float, d: float, level: int = 0) -> dict:
    return {
        "slotId": str(uuid4()),
        "roomType": room_type,
        "dimensions": {"minWidthM": w, "minDepthM": d},
        "floorLevel": level,
    }


def _evidence() -> dict:
    reviewer_id = str(uuid4())
    return {
        "status": "REVIEWED",
        "ruleSetVersion": "syn-v1",
        "constraints": [
            {
                "ruleId": f"edge-{i}",
                "type": "setback",
                "source": {
                    "sourceVersion": "syn-v1",
                    "sourceLocator": f"synthetic://edge-{i}",
                    "jurisdiction": "Synthetic North Council",
                },
                "parcelEdgeIndex": i,
                "distanceM": 1.0,
                "applicability": {"status": "APPLICABLE", "basis": "synthetic test fixture"},
                "reviewedBy": reviewer_id,
                "reviewReference": "REV-SYN-001",
            }
            for i in range(4)
        ],
        "gaps": [],
    }


def test_feasibility_enforces_plot_coverage_floors_and_unresolved_jurisdiction():
    req = LandFeasibilityRequest.model_validate({
        "schemaVersion": "captain-land-feasibility/1",
        "projectId": str(uuid4()),
        "landRevisionId": str(uuid4()),
        "requirementsRevisionId": str(uuid4()),
        "land": _parcel(10.0, 10.0),
        "roomProgram": {
            "level": 0,
            "floorCount": 1,
            "catalogueVersion": "residential-v2",
            "rooms": [_slot("livingRoom", 6.0, 6.0), _slot("bedroom", 4.0, 4.0)],  # 52 m2 on 100 m2 parcel = 52%
        },
        "regulatoryEvidence": _evidence(),
        "syntheticReviewedSetbacks": True,
        "applicableConstraints": {
            "jurisdictionId": "Synthetic North Council",
            "constraintSetVersion": "syn-1",
            "legalStatusVerified": False,
            "maxPlotCoveragePercent": 45.0,
        },
    })
    res = assess_land_feasibility(req)
    assert res["status"] == "INFEASIBLE"
    assert any(d["code"] == "PLOT_COVERAGE_EXCEEDED" for d in res["diagnostics"])

    unres = req.model_copy(
        update={
            "applicableConstraints": ApplicableRegulatoryConstraints(
                jurisdictionId=None,
                unresolvedCategories=["REG-01"],
            )
        }
    )
    res_unres = assess_land_feasibility(unres)
    assert res_unres["status"] == "NEEDS_REVIEW"


def test_generation_and_plan_validation_enforce_identical_far_and_coverage_limits():
    pid, lid, rid = str(uuid4()), str(uuid4()), str(uuid4())
    land = _parcel(16.0, 14.0)  # 224 m2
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
            "seed": 7,
        },
        "syntheticReviewedSetbacks": True,
        "applicableConstraints": {
            "jurisdictionId": "Synthetic North Council",
            "constraintSetVersion": "syn-1",
            "maxPlotCoveragePercent": 80.0,
            "maxFloorAreaRatio": 1.5,
            "maxFloors": 2,
        },
    })
    ok_res = run_generation(req)
    assert ok_res["outcome"] == "SUCCESS"
    geom = ok_res["alternatives"][0]["geometry"]

    val_ok = validate_plan(PlanValidationRequest.model_validate({
        "schemaVersion": "captain-plan-validation/1",
        "projectId": pid,
        "landRevisionId": lid,
        "land": land,
        "setbackDistancesM": [1.0, 1.0, 1.0, 1.0],
        "applicableConstraints": {
            "jurisdictionId": "Synthetic North Council",
            "constraintSetVersion": "syn-1",
            "maxPlotCoveragePercent": 80.0,
            "maxFloorAreaRatio": 1.5,
            "maxFloors": 2,
        },
        "geometry": geom,
    }))
    assert val_ok["geometryValid"] is True

    # Strict coverage cap (10% of 224 m2 = 22.4 m2) blocks both generation and validation identically.
    strict_constraints = ApplicableRegulatoryConstraints(
        jurisdictionId="Synthetic North Council",
        constraintSetVersion="syn-strict",
        maxPlotCoveragePercent=10.0,
    )
    gen_blocked = run_generation(req.model_copy(update={"applicableConstraints": strict_constraints}))
    assert gen_blocked["outcome"] == "INFEASIBLE"
    assert gen_blocked["reasonCode"] == "PLOT_COVERAGE_EXCEEDED"

    val_blocked = validate_plan(PlanValidationRequest.model_validate({
        "schemaVersion": "captain-plan-validation/1",
        "projectId": pid,
        "landRevisionId": lid,
        "land": land,
        "setbackDistancesM": [1.0, 1.0, 1.0, 1.0],
        "applicableConstraints": strict_constraints.model_dump(mode="json"),
        "geometry": geom,
    }))
    assert val_blocked["geometryValid"] is False
    assert any(d["code"] == "PLOT_COVERAGE_EXCEEDED" and d["severity"] == "CRITICAL" for d in val_blocked["diagnostics"])


def test_extended_rules_and_d06_compare_endpoint():
    # Height, parking, staircase width, min plot area, min room area, natural light checks.
    bad_feas = evaluate_plan_compliance(
        land_area_m2=100.0,
        floors=[
            {
                "level": 0,
                "rooms": [
                    {"type": "bedroom", "polygon": [{"x": 0, "y": 0}, {"x": 2, "y": 0}, {"x": 2, "y": 2}, {"x": 0, "y": 2}, {"x": 0, "y": 0}], "wallIds": ["w1"]},
                    {"type": "staircase", "polygon": [{"x": 2, "y": 0}, {"x": 2.7, "y": 0}, {"x": 2.7, "y": 2.5}, {"x": 2, "y": 2.5}, {"x": 2, "y": 0}], "wallIds": ["w2"]},
                ],
                "openings": [],
            },
            {
                "level": 1,
                "rooms": [],
                "openings": [],
            },
        ],
        constraints=ApplicableRegulatoryConstraints(
            jurisdictionId="Synthetic Council",
            maxBuildingHeightM=5.0,
            assumedFloorHeightM=3.0,
            minPlotAreaM2=150.0,
            minParkingSpaces=1,
            minStaircaseWidthM=0.9,
            minRoomAreasM2={"bedroom": 6.0},
            requireNaturalLightingWindow=True,
        ),
    )
    assert set(bad_feas.blocking_codes) >= {
        "MIN_PLOT_AREA_NOT_MET",
        "BUILDING_HEIGHT_EXCEEDED",
        "PARKING_REQUIREMENT_UNMET",
        "ROOM_MIN_DIMENSION_VIOLATION",
        "STAIRCASE_WIDTH_INSUFFICIENT",
        "NATURAL_LIGHTING_VENTILATION_INSUFFICIENT",
    }

    # Test D06 /internal/v1/plans/compare FastAPI route on real generated alternatives.
    from fastapi.testclient import TestClient
    from app.internal.auth import AUTH_HEADER, InternalAuth
    from app.main import create_app

    token = "test-token-value-for-regulations-m6-123456"
    app = create_app(InternalAuth.from_tokens([token]))
    client = TestClient(app)
    pid, lid, rid = str(uuid4()), str(uuid4()), str(uuid4())
    land = _parcel(16.0, 14.0)
    gen_resp = client.post(
        "/internal/v1/generation/run",
        headers={AUTH_HEADER: token},
        json={
            "schemaVersion": "captain-generation-run/1",
            "input": {
                "schemaVersion": "m6-generation-input/0.1-draft",
                "projectId": pid,
                "landRevisionId": lid,
                "requirementsRevisionId": rid,
                "land": land,
                "roomProgram": {
                    "level": 0,
                    "catalogueVersion": "synthetic-fixture-v1",
                    "rooms": [
                        {"slotId": str(uuid4()), "roomType": "livingRoom", "dimensions": {"minWidthM": 4.0, "minDepthM": 3.0}},
                        {"slotId": str(uuid4()), "roomType": "kitchen", "dimensions": {"minWidthM": 2.5, "minDepthM": 2.5}},
                        {"slotId": str(uuid4()), "roomType": "bedroom", "dimensions": {"minWidthM": 3.0, "minDepthM": 3.0}},
                        {"slotId": str(uuid4()), "roomType": "bathroom", "dimensions": {"minWidthM": 2.0, "minDepthM": 2.0}},
                    ],
                },
                "adjacencyPreferences": [],
                "regulatoryEvidence": _evidence(),
                "seed": 7,
            },
            "syntheticReviewedSetbacks": True,
            "applicableConstraints": {
                "jurisdictionId": "Synthetic North Council",
                "maxFloorAreaRatio": 1.5,
            },
        },
    )
    assert gen_resp.status_code == 200
    gen_data = gen_resp.json()
    assert gen_data["outcome"] == "SUCCESS"
    assert len(gen_data["alternatives"]) == 3

    cmp_resp = client.post(
        "/internal/v1/plans/compare",
        headers={AUTH_HEADER: token},
        json={
            "jobId": str(uuid4()),
            "projectId": pid,
            "landRevisionId": lid,
            "requirementsRevisionId": rid,
            "alternatives": gen_data["alternatives"],
        },
    )
    assert cmp_resp.status_code == 200
    cmp_data = cmp_resp.json()
    assert cmp_data["schemaVersion"] == "captain-plan-comparison/1"
    assert len(cmp_data["alternatives"]) == 3
    for alt in cmp_data["alternatives"]:
        assert alt["roomCount"] == 4
        assert alt["supportedAreaM2"] > 0
        assert alt["d06ProjectionHash"].startswith("sha256:")
