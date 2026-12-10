"""Rotated and irregular land: the plan is worked out square-on and stored in the confirmed land coordinates."""
import math

import pytest
from shapely.geometry import Polygon
from shapely.ops import unary_union

from app.drawings.package import build
from app.editing.v3 import EditRequestV3, edit
from app.geometry.contract_v3 import verify
from app.geometry.planning_frame import plan_angle, turn_points
from tests.v3.test_architecture_v3 import TWO_STOREY
from tests.v3.test_generation_v3 import PARCEL, run

# A concave L-shaped parcel; the road runs along the first edge.
L_PARCEL = [(0, 0), (26, 0), (26, 16), (16, 16), (16, 30), (0, 30)]
L_ROLES = ("FRONT", "SIDE", "REAR", "SIDE", "REAR", "SIDE")


def rotated(parcel, degrees):
    a = math.radians(degrees)
    return [(round(x * math.cos(a) - y * math.sin(a), 4), round(x * math.sin(a) + y * math.cos(a), 4)) for x, y in parcel]


def check_inside(result, parcel, degrees):
    assert result["outcome"] == "SUCCESS", result["reasonCode"]
    for alternative in result["v3"]["alternatives"]:
        geometry = alternative["geometryV3"]
        assert verify(geometry)
        # the confirmed parcel is carried unchanged
        assert [(p["x"], p["y"]) for p in geometry["site"]["parcel"]] == [(float(x), float(y)) for x, y in parcel]
        buildable = unary_union([Polygon([(p["x"], p["y"]) for p in part]) for part in geometry["envelope"]["parts"]])
        for floor in geometry["floors"]:
            for space in floor["spaces"]:
                room = Polygon([(p["x"], p["y"]) for p in space["polygon"]])
                assert buildable.buffer(0.002).covers(room), space["name"]
            assert plan_angle(geometry["floors"]) == pytest.approx(((degrees + 45) % 90) - 45, abs=0.01)


def test_turning_points_is_reversible_and_leaves_other_values_alone():
    doc = {"walls": [{"start": {"x": 1.25, "y": 2.5}, "thickness": 0.23}], "atM": 4.0}
    back = turn_points(turn_points(doc, 17.3, places=6), -17.3, places=4)
    assert back == doc


@pytest.mark.parametrize("degrees", [0.0, 17.3, -31.0, 90.0])
def test_a_rotated_parcel_gives_the_same_homes_as_a_square_one(degrees):
    # the land is turned together with north, so the sun sees the same house in the same place
    straight, turned = run(), run(parcel=rotated(PARCEL, degrees), north=(-degrees) % 360)
    check_inside(turned, rotated(PARCEL, degrees), degrees)
    assert len(turned["alternatives"]) == len(straight["alternatives"])
    area = lambda r: sorted(a["geometryV3"]["areas"]["grossFloorAreaM2"] for a in r["v3"]["alternatives"])
    assert area(turned) == pytest.approx(area(straight), abs=0.05)


@pytest.mark.parametrize("degrees", [0.0, 23.0])
def test_concave_parcels(degrees):
    parcel = rotated(L_PARCEL, degrees)
    check_inside(run(parcel=parcel, roles=L_ROLES, provenance="USER_ESTIMATED"), parcel, degrees)


def test_multi_storey_on_rotated_land_can_be_edited_and_drawn():
    parcel = rotated(PARCEL, 28.0)
    result = run(parcel=parcel, programme=TWO_STOREY, floors=2)
    check_inside(result, parcel, 28.0)
    geometry = result["v3"]["alternatives"][0]["geometryV3"]
    room = next(s for s in geometry["floors"][0]["spaces"] if s["category"] == "ROOM")
    edited = edit(EditRequestV3.model_validate({
        "schemaVersion": "captain-plan-edit/3", "geometry": geometry, "baseIntegrityHash": geometry["integrityHash"],
        "operations": [{"op": "RENAME_ROOM", "level": 0, "spaceId": room["id"], "name": "Family room"}]}))
    assert edited["status"] == "ACCEPTED", edited["rejections"]
    new = edited["geometry"]
    assert verify(new) and new["parentIntegrityHash"] == geometry["integrityHash"]
    assert new["site"] == geometry["site"] and new["envelope"] == geometry["envelope"]
    assert [s["polygon"] for s in new["floors"][0]["spaces"]] == [s["polygon"] for s in geometry["floors"][0]["spaces"]]
    kinds = {a.kind for a in build(new, project_name="Synthetic", date="2026-12-01")}
    assert {"PDF_A3", "DXF", "SVG"} <= kinds


@pytest.mark.parametrize("degrees", [17.3, 23.0, -31.0, 36.87])
@pytest.mark.parametrize("floors", [1, 2])
def test_every_saved_layout_of_rotated_land_passes_the_server_plan_check(degrees, floors):
    """Turning back to land coordinates must not leave slivers where one room's corner meets another's wall."""
    import json

    from app.internal.generation_v3 import GenerationRunRequestV3, run_generation_v3
    from app.internal.plan_validation import PlanValidationRequest, validate_plan
    from tests.v3.test_generation_v3 import payload

    extra = {"programme": TWO_STOREY, "floors": 2} if floors == 2 else {}
    request = payload(parcel=rotated(PARCEL, degrees), **extra)
    result = run_generation_v3(GenerationRunRequestV3.model_validate_json(json.dumps(request)))
    assert result["alternatives"]
    for alternative in result["alternatives"]:
        verdict = validate_plan(PlanValidationRequest.model_validate_json(json.dumps({
            "schemaVersion": "captain-plan-validation/1", "projectId": request["input"]["projectId"],
            "landRevisionId": request["input"]["landRevisionId"], "land": request["input"]["land"],
            "geometry": alternative["geometry"], "setbackDistancesM": [3, 1, 2, 1]})))
        assert verdict["geometryValid"], verdict["diagnostics"]


def test_a_wall_move_behaves_the_same_on_rotated_land():
    def move(geometry, wall_id, delta):
        return edit(EditRequestV3.model_validate({
            "schemaVersion": "captain-plan-edit/3", "geometry": geometry, "baseIntegrityHash": geometry["integrityHash"],
            "operations": [{"op": "MOVE_WALL", "level": 0, "wallId": wall_id, "deltaM": delta}]}))

    straight = run()["v3"]["alternatives"][0]["geometryV3"]
    turned = run(parcel=rotated(PARCEL, 17.3))["v3"]["alternatives"][0]["geometryV3"]
    outcomes = []
    for index, wall in enumerate(straight["floors"][0]["walls"]):
        if wall["kind"] != "INTERIOR":
            continue
        # the same wall of the same layout: both runs list walls in the same order
        a, b = move(straight, wall["id"], 0.2), move(turned, turned["floors"][0]["walls"][index]["id"], 0.2)
        assert a["status"] == b["status"], (a["rejections"], b["rejections"])
        outcomes.append(a["status"])
        if b["status"] == "ACCEPTED":
            assert verify(b["geometry"]) and plan_angle(b["geometry"]["floors"]) == pytest.approx(17.3, abs=0.01)
            areas = lambda r: [s["polygonAreaM2"] for s in r["geometry"]["floors"][0]["spaces"]]
            assert areas(b) == pytest.approx(areas(a), abs=0.01)
    assert "ACCEPTED" in outcomes
