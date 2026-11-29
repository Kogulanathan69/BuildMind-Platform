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
