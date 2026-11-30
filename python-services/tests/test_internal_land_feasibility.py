"""Regression tests for /internal/v1/land/feasibility synthetic-fixture-v1 core path."""

from fastapi.testclient import TestClient

from app.internal.auth import InternalAuth
from app.main import create_app


def _make_feasibility_payload(width: float, depth: float) -> dict:
    slot_ids = [
        "10000000-0000-4000-8000-000000000001",
        "10000000-0000-4000-8000-000000000002",
        "10000000-0000-4000-8000-000000000003",
        "10000000-0000-4000-8000-000000000004",
        "10000000-0000-4000-8000-000000000005",
    ]
    rooms = [
        {"slotId": slot_ids[0], "roomType": "livingRoom", "dimensions": {"minWidthM": 4.0, "minDepthM": 3.0}, "floorLevel": 0},
        {"slotId": slot_ids[1], "roomType": "kitchen", "dimensions": {"minWidthM": 2.5, "minDepthM": 2.5}, "floorLevel": 0},
        {"slotId": slot_ids[2], "roomType": "bedroom", "dimensions": {"minWidthM": 3.0, "minDepthM": 3.0}, "floorLevel": 0},
        {"slotId": slot_ids[3], "roomType": "bedroom", "dimensions": {"minWidthM": 3.0, "minDepthM": 3.0}, "floorLevel": 0},
        {"slotId": slot_ids[4], "roomType": "bathroom", "dimensions": {"minWidthM": 2.0, "minDepthM": 2.0}, "floorLevel": 0},
    ]
    constraints = [
        {
            "ruleId": "synthetic-setback-rule",
            "type": "setback",
            "source": {
                "sourceVersion": "1",
                "sourceLocator": "synthetic://setback",
                "jurisdiction": "synthetic",
            },
            "parcelEdgeIndex": idx,
            "distanceM": 1.0,
            "applicability": {"status": "APPLICABLE", "basis": "synthetic setback"},
            "reviewedBy": "20000000-0000-4000-8000-000000000001",
            "reviewReference": "synthetic-review",
        }
        for idx in range(4)
    ]
    return {
        "schemaVersion": "captain-land-feasibility/1",
        "projectId": "30000000-0000-4000-8000-000000000001",
        "landRevisionId": "30000000-0000-4000-8000-000000000002",
        "requirementsRevisionId": "30000000-0000-4000-8000-000000000003",
        "land": {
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
        },
        "roomProgram": {
            "level": 0,
            "floorCount": 1,
            "catalogueVersion": "synthetic-fixture-v1",
            "rooms": rooms,
        },
        "regulatoryEvidence": {
            "status": "REVIEWED",
            "ruleSetVersion": "synthetic-captain-v1",
            "constraints": constraints,
            "gaps": [],
        },
        "syntheticReviewedSetbacks": True,
        "applicableConstraints": None,
    }


def test_internal_land_feasibility_core_path_succeeds_without_validation_error() -> None:
    app = create_app(auth=InternalAuth((), required=False))
    client = TestClient(app)

    res = client.post("/internal/v1/land/feasibility", json=_make_feasibility_payload(15.0, 12.0))
    assert res.status_code == 200, res.text
    body = res.json()
    assert body["status"] == "FEASIBLE"
    assert body["landAreaM2"] == 180.0
    assert body["buildableAreaM2"] > body["requiredAreaM2"]


def test_internal_land_feasibility_core_path_rejects_insufficient_tiny_plot() -> None:
    app = create_app(auth=InternalAuth((), required=False))
    client = TestClient(app)

    res = client.post("/internal/v1/land/feasibility", json=_make_feasibility_payload(5.0, 5.0))
    assert res.status_code == 200, res.text
    body = res.json()
    assert body["status"] == "INFEASIBLE"
    assert any(d["code"] == "BUILDABLE_AREA_INSUFFICIENT" for d in body["diagnostics"])
