"""V3 regulation-driven generation: site context, envelope integration, road-facing entrance, holds.

All regulatory values come from the SYNTHETIC fixture (tests/v3/fixtures.py).
"""
import json
from uuid import UUID, uuid4

import pytest
from fastapi.testclient import TestClient
from pydantic import ValidationError
from shapely.geometry import Polygon

from app.architecture.site_orientation import front_frontage, quarter_turns_towards_road, turn_floors
from app.internal.auth import AUTH_HEADER, InternalAuth
from app.internal.generation_v3 import GenerationRunRequestV3, run_generation_v3
from app.main import create_app
from tests.v3.fixtures import JURISDICTION, full_synthetic_set, rule

FRAME = {"type": "localCartesian", "unit": "m", "origin": {"x": 0.0, "y": 0.0}, "xDirection": "right", "yDirection": "up"}
TOKEN = "synthetic-python-internal-token-0123456789abcdef"
PARCEL = [(0, 0), (20, 0), (20, 30), (0, 30)]
PROGRAMME = [("bedroom", 3, 3), ("bedroom", 3, 3), ("livingRoom", 4, 3), ("kitchen", 2.5, 2.5),
             ("bathroom", 2, 2), ("bathroom", 2, 2)]
NO_HEIGHT = [r for r in full_synthetic_set() if r.category != "BUILDING_HEIGHT_MAX"]


def payload(parcel=PARCEL, roles=("FRONT", "SIDE", "REAR", "SIDE"), rules=None, jurisdiction=JURISDICTION,
            north=0.0, provenance="SURVEY_EXTRACTED", programme=PROGRAMME, floors=1, **site_extra):
    rules = NO_HEIGHT if rules is None else rules
    ring = [*parcel, parcel[0]]
    return {
        "schemaVersion": "captain-generation-run/3",
        "input": {
            "schemaVersion": "m6-generation-input/0.1-draft", "projectId": str(uuid4()),
            "landRevisionId": str(uuid4()), "requirementsRevisionId": str(uuid4()),
            "land": {"schemaVersion": "metric-land/0.1-draft", "coordinateSystem": FRAME,
                     "boundary": {"exterior": [{"x": x, "y": y} for x, y in ring], "holes": []}},
            "floorCount": floors,
            "roomProgram": {"level": 0, "catalogueVersion": "synthetic-fixture-v1", "rooms": [
                {"slotId": str(UUID(int=0x300 + i)), "roomType": p[0], "dimensions": {"minWidthM": p[1], "minDepthM": p[2]},
                 "floorLevel": p[3] if len(p) > 3 else 0}
                for i, p in enumerate(programme)]},
            "adjacencyPreferences": [],
            "regulatoryEvidence": {"status": "MISSING", "ruleSetVersion": None, "constraints": [],
                                   "gaps": [{"code": "V3_RULES_SUPPLIED_SEPARATELY"}]},
            "seed": 7,
        },
        "site": {"northBearingDeg": north, "boundaryProvenance": provenance, "edgeRoles": list(roles), **site_extra},
        "regulation": {"jurisdictionId": jurisdiction, "onDate": "2026-12-01",
                       "rules": [json.loads(r.model_dump_json()) for r in rules]},
    }


def run(**kw):
    return run_generation_v3(GenerationRunRequestV3.model_validate_json(json.dumps(payload(**kw))))


def codes(result):
    return {d["code"] for a in result["alternatives"] for d in a["validation"]["diagnostics"]}


def entrance_side(alternative):
    floor = next(f for f in alternative["geometry"]["floors"] if f["level"] == 0)
    walls = {w["id"]: w for w in floor["walls"]}
    xs = [p["x"] for r in floor["rooms"] for p in r["polygon"]]
    ys = [p["y"] for r in floor["rooms"] for p in r["polygon"]]
    box = (min(xs), min(ys), max(xs), max(ys))
    sides = set()
    for o in floor["openings"]:
        w = walls[o["wallId"]]
        if o["type"] != "door" or abs(w["thickness"] - 0.23) > 1e-9:
            continue
        mx, my = (w["start"]["x"] + w["end"]["x"]) / 2, (w["start"]["y"] + w["end"]["y"]) / 2
        if abs(my - box[1]) < 1e-6: sides.add("S")
        if abs(my - box[3]) < 1e-6: sides.add("N")
        if abs(mx - box[0]) < 1e-6: sides.add("W")
        if abs(mx - box[2]) < 1e-6: sides.add("E")
    return sides


# ------------------------------------------------------------------ orientation primitives
def test_quarter_turn_round_trip_is_exact():
    floors = [{"level": 0, "rooms": [{"polygon": [{"x": 1.25, "y": 2.5}, {"x": 4.0, "y": 2.5}, {"x": 4.0, "y": 6.0}]}],
               "walls": [{"start": {"x": 1.25, "y": 2.5}, "end": {"x": 4.0, "y": 2.5}}], "openings": []}]
    for k in range(4):
        assert turn_floors(turn_floors(floors, k), (4 - k) % 4) == floors


def test_front_edge_normal_and_turn_selection():
    parcel = Polygon(PARCEL)
    north = front_frontage(parcel, PARCEL, ("SIDE", "SIDE", "FRONT", "SIDE"))
    assert north.edgeIndex == 2 and north.outwardNormal == pytest.approx((0, 1))
    assert quarter_turns_towards_road(north.outwardNormal) == 2
    assert quarter_turns_towards_road((0, -1)) == 0
    assert quarter_turns_towards_road((1, 0)) == 3
    assert front_frontage(parcel, PARCEL, ("SIDE",) * 4) is None


# ------------------------------------------------------------------ generation
def test_scenario_a_v3_generates_distinct_alternatives_inside_the_v3_envelope():
    result = run()
    assert result["outcome"] == "SUCCESS" and len(result["alternatives"]) == 3
    envelope = Polygon([(1, 3), (19, 3), (19, 28), (1, 28)])  # side 1, front 3 (edge 0 at y=0), rear 2
    for alt in result["alternatives"]:
        for floor in alt["geometry"]["floors"]:
            for room in floor["rooms"]:
                assert envelope.buffer(1e-6).covers(Polygon([(p["x"], p["y"]) for p in room["polygon"]]))
        v = alt["validation"]
        assert v["ruleSetVersion"].startswith("bm-rule/3.0:synthetic:")
        assert not v["hasBlockingIssues"]
    assert {"SYNTHETIC_REGULATORY_EVIDENCE", "PRELIMINARY_NOT_APPROVAL", "CONCEPT_REQUIRES_PROFESSIONAL_REVIEW",
            "BOUNDARY_NOT_SURVEY_VERIFIED"} <= codes(result)
    assert len({a["diversitySignature"]["value"] for a in result["alternatives"]}) == 3


@pytest.mark.parametrize("roles,expected", [
    (("FRONT", "SIDE", "REAR", "SIDE"), "S"),
    (("REAR", "SIDE", "FRONT", "SIDE"), "N"),
    (("SIDE", "FRONT", "SIDE", "REAR"), "E"),
    (("SIDE", "REAR", "SIDE", "FRONT"), "W"),
])
def test_entrance_faces_the_confirmed_road(roles, expected):
    result = run(roles=roles)
    assert result["outcome"] == "SUCCESS"
    facing = [expected in entrance_side(a) for a in result["alternatives"]]
    flagged = ["ENTRANCE_NOT_ROAD_FACING" in {d["code"] for d in a["validation"]["diagnostics"]}
               for a in result["alternatives"]]
    # Every alternative either faces the road or says honestly that it does not.
    assert all(f or w for f, w in zip(facing, flagged))
    assert any(facing)


def test_missing_frontage_and_north_are_reported():
    result = run(roles=("SIDE", "SIDE", "REAR", "SIDE"), north=None, provenance="USER_ESTIMATED",
                 rules=[*NO_HEIGHT])
    assert result["outcome"] == "SUCCESS"
    assert {"ROAD_FRONTAGE_NOT_ESTABLISHED", "NORTH_NOT_ESTABLISHED", "BOUNDARY_NOT_SURVEY_VERIFIED"} <= codes(result)


def test_scenario_c_narrow_frontage_parcel():
    narrow = [(0, 0), (9, 0), (9, 40), (0, 40)]
    result = run(parcel=narrow, programme=PROGRAMME[:4] + [("bathroom", 2, 2)])
    assert result["outcome"] in ("SUCCESS", "NEEDS_REVIEW", "INFEASIBLE")
    if result["outcome"] == "SUCCESS":
        for alt in result["alternatives"]:
            xs = [p["x"] for f in alt["geometry"]["floors"] for r in f["rooms"] for p in r["polygon"]]
            assert min(xs) >= 1 - 1e-6 and max(xs) <= 8 + 1e-6
    else:
        assert result["alternatives"] == [] and result["reasonCode"]


def test_scenario_e_insufficient_land_is_infeasible():
    result = run(parcel=[(0, 0), (8, 0), (8, 9), (0, 9)])
    assert result["outcome"] == "INFEASIBLE" and result["alternatives"] == []


def test_scenario_g_missing_regulation_evidence_needs_review():
    result = run(rules=[r for r in NO_HEIGHT if r.category != "SETBACK_REAR"])
    assert result["outcome"] == "NEEDS_REVIEW" and result["reasonCode"] == "SETBACK_NOT_ESTABLISHED"


def test_scenario_h_unresolved_jurisdiction_needs_review():
    result = run(jurisdiction=None)
    assert result["outcome"] == "NEEDS_REVIEW" and result["reasonCode"] == "RULE_UNRESOLVED"


def test_unknown_edge_role_needs_review():
    result = run(roles=("FRONT", "UNKNOWN", "REAR", "SIDE"))
    assert result["outcome"] == "NEEDS_REVIEW"


def test_coverage_cap_drops_oversized_concepts_honestly():
    tight = [rule("PLOT_COVERAGE_MAX", 10.0) if r.category == "PLOT_COVERAGE_MAX" else r for r in NO_HEIGHT]
    result = run(rules=tight)  # 10 % of 600 m² = 60 m² ground cap
    assert result["outcome"] in ("INFEASIBLE", "NEEDS_REVIEW")
    assert result["alternatives"] == []


def test_real_rules_refused_and_activation_flag_cannot_be_set():
    real = [rule(r.category, r.value, rule_id=f"REAL-{r.category}", synthetic=False) for r in NO_HEIGHT]
    result = run(rules=real)
    assert result["outcome"] == "NEEDS_REVIEW"
    body = payload()
    body["regulation"]["realRuleActivationAuthorised"] = True
    with pytest.raises(ValidationError):
        GenerationRunRequestV3.model_validate_json(json.dumps(body))


def test_generation_is_deterministic_apart_from_timestamps():
    body = payload()
    a = run_generation_v3(GenerationRunRequestV3.model_validate_json(json.dumps(body)))
    b = run_generation_v3(GenerationRunRequestV3.model_validate_json(json.dumps(body)))
    assert [x["geometry"] for x in a["alternatives"]] == [x["geometry"] for x in b["alternatives"]]


# ------------------------------------------------------------------ HTTP routes (authenticated)
def _client():
    return TestClient(create_app(InternalAuth.from_tokens([TOKEN])), raise_server_exceptions=False)


def _post(c, path, body, token=TOKEN):
    headers = {"Content-Type": "application/json"}
    if token:
        headers[AUTH_HEADER] = token
    return c.post(path, content=json.dumps(body), headers=headers)


def test_v3_routes_require_auth_and_return_evidence():
    c = _client()
    body = payload()
    assert _post(c, "/internal/v1/generation/run", body, token=None).status_code == 401
    response = _post(c, "/internal/v1/generation/run", body)
    assert response.status_code == 200 and response.json()["outcome"] == "SUCCESS"

    env_body = {"schemaVersion": "captain-envelope-evaluate/3", "projectId": "p", "landRevisionId": "l",
                "land": body["input"]["land"], "site": body["site"], "regulation": body["regulation"], "floors": 1}
    assert _post(c, "/internal/v3/envelope/evaluate", env_body, token=None).status_code == 401
    env = _post(c, "/internal/v3/envelope/evaluate", env_body).json()
    assert env["status"] == "FEASIBLE" and env["syntheticEvidence"] is True
    assert env["site"]["legallyCertifiedBoundary"] is False
    applied = [e for e in env["evidence"] if e["status"] == "APPLIED"]
    assert {e["category"] for e in applied} >= {"SETBACK_FRONT", "SETBACK_REAR", "SETBACK_SIDE", "PLOT_COVERAGE_MAX"}
    assert all(e["sourceDocument"] == "SYNTHETIC-FIXTURE" for e in applied if e["ruleId"])
    env_body["regulation"]["realRuleActivationAuthorised"] = True
    assert _post(c, "/internal/v3/envelope/evaluate", env_body).status_code == 422


def test_each_alternative_carries_per_rule_evidence_identical_to_the_validate_route():
    from app.internal.generation_v3 import RegulationValidationRequestV3, validate_regulation_request

    p = payload()
    result = run_generation_v3(GenerationRunRequestV3.model_validate_json(json.dumps(p)))
    assert result["v3"]["alternatives"]
    for alt in result["v3"]["alternatives"]:
        ev = alt["regulationValidation"]
        assert ev["geometryIntegrityHash"] == alt["geometryV3"]["integrityHash"]
        again = validate_regulation_request(RegulationValidationRequestV3.model_validate_json(json.dumps({
            "schemaVersion": "captain-regulation-validate/3", "geometry": alt["geometryV3"],
            "land": p["input"]["land"], "regulation": p["regulation"]})))
        assert again == ev
