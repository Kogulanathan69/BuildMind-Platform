"""Parking, driveway access and pedestrian path (M18). Dimensions are design defaults; rules SYNTHETIC."""
import json

from shapely.geometry import Polygon

from app.internal.generation_v3 import GenerationRunRequestV3, plan_site_elements, run_generation_v3, validate_concept
from tests.v3.fixtures import rule
from tests.v3.test_generation_v3 import NO_HEIGHT, codes, payload


def request(parking=1, **kw):
    body = payload(**kw)
    body["design"] = {"parkingSpaces": parking}
    return GenerationRunRequestV3.model_validate_json(json.dumps(body))


def test_bays_and_path_are_on_the_parcel_clear_of_the_building_and_reach_the_road():
    run = request(parking=2, rules=[*NO_HEIGHT, rule("MIN_PARKING_SPACES", 2)])
    result = run_generation_v3(run)
    assert result["outcome"] == "SUCCESS"
    parcel = Polygon([(0, 0), (20, 0), (20, 30), (0, 30)])
    for alt in result["alternatives"]:
        floors = alt["geometry"]["floors"]
        elements, layout = plan_site_elements(run.input, floors, run)
        bays = [Polygon([(p.x, p.y) for p in e.polygon]) for e in elements if e.kind == "PARKING_BAY"]
        assert len(bays) == 2
        ground = min(floors, key=lambda f: f["level"])
        building = Polygon([(p["x"], p["y"]) for r in ground["rooms"] for p in r["polygon"]]).convex_hull
        for bay in bays:
            assert parcel.buffer(1e-6).covers(bay) and not bay.intersects(building)
            assert abs(bay.bounds[1] - 0.0) < 1e-6  # touches the confirmed front boundary (y = 0): direct road access
            assert abs(bay.area - 12.5) < 1e-6
        assert not bays[0].intersects(bays[1])
        path = [e for e in elements if e.kind == "PEDESTRIAN_PATH"]
        assert path and min(p.y for p in path[0].polygon) == 0
        report, _ = validate_concept(run.input, floors, run, _app(), [])
        assert [c for c in report.checks if c.category == "MIN_PARKING_SPACES"][0].outcome == "PASS"
    assert "SITE_ACCESS_DESIGN_DEFAULTS" in codes(result)


def _app():
    from app.internal.generation_v3 import resolve_v3
    run = request(parking=2, rules=[*NO_HEIGHT, rule("MIN_PARKING_SPACES", 2)])
    return resolve_v3(run.input.land, run.regulation, 1)


def test_too_many_bays_and_missing_frontage_are_reported():
    result = run_generation_v3(request(parking=8))
    assert "PARKING_NOT_FULLY_ACCOMMODATED" in codes(result)
    result = run_generation_v3(request(parking=1, roles=("SIDE", "SIDE", "REAR", "SIDE")))
    assert "SITE_ACCESS_FRONTAGE_NOT_ESTABLISHED" in codes(result)


def test_insufficient_parking_fails_the_rule_honestly():
    result = run_generation_v3(request(parking=1, rules=[*NO_HEIGHT, rule("MIN_PARKING_SPACES", 2)]))
    assert result["alternatives"] == [] and result["outcome"] in ("INFEASIBLE", "NEEDS_REVIEW")


def test_v3_alternatives_carry_independent_site_access_validation():
    from tests.v3.test_architecture_v3 import req, run

    doc = run(requirements=req(parkingSpaces=2))
    for a in doc["v3"]["alternatives"]:
        v = a["siteAccessValidation"]
        bays = [c for c in v["checks"] if c["kind"] == "PARKING_BAY"]
        assert len(bays) == 2 and all(c["access"] in ("DIRECT", "DRIVEWAY") and c["manoeuvring"] == "REVIEW_REQUIRED" for c in bays)
        assert v["passed"], v["issues"]


def test_site_access_validator_rejects_a_bay_without_road_access():
    import copy

    from app.architecture.site_layout import validate_site_access
    from tests.v3.test_architecture_v3 import req, run

    g = copy.deepcopy(run(requirements=req(parkingSpaces=1))["v3"]["alternatives"][0]["geometryV3"])
    bay = next(e for e in g["siteElements"] if e["kind"] == "PARKING_BAY")
    ys = [p["y"] for p in g["site"]["parcel"]]
    shift = (max(ys) - 6.0) - min(p["y"] for p in bay["polygon"])  # move the bay to the rear, away from the road
    for p in bay["polygon"]:
        p["y"] += shift
    codes = {i["code"] for i in validate_site_access(g)["issues"]}
    assert "NO_ROAD_ACCESS" in codes

