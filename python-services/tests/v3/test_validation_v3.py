"""Deterministic per-rule regulation validation (M12). SYNTHETIC rules only."""
import json

import pytest

from app.geometry.contract_v3 import upgrade_v01
from app.regulations.v3 import ProjectContext, authoritative_rules, resolve_applicability
from app.regulations.v3.validation import validate_geometry
from tests.v3.fixtures import JURISDICTION, ON_DATE, full_synthetic_set, rule
from tests.v3.test_contract_v3 import _site, engine_alternative  # noqa: F401  (module fixture)
from tests.v3.test_generation_v3 import NO_HEIGHT, _client, _post, codes, payload, run


def app_for(rules, room_types=("bedroom", "kitchen", "livingRoom", "bathroom"), floors=2, **ctx):
    usable, _ = authoritative_rules(rules)
    return resolve_applicability(usable, ProjectContext(jurisdictionId=ctx.pop("jurisdictionId", JURISDICTION),
                                                        onDate=ON_DATE, floors=floors, plotAreaM2=600, **ctx),
                                 room_types=room_types)


@pytest.fixture(scope="module")
def doc(engine_alternative):  # noqa: F811
    return json.loads(upgrade_v01(engine_alternative["geometry"], site=_site()).model_dump_json())


def by(report, category):
    return [c for c in report.checks if c.category == category]


def test_pass_and_fail_carry_measured_limit_and_provenance(doc):
    report = validate_geometry(doc, app_for(NO_HEIGHT))
    front = by(report, "SETBACK_FRONT")[0]
    assert front.outcome == "PASS" and front.measured >= 3.0 and front.limit == 3.0
    assert front.ruleId == "SYN-SETBACK_FRONT" and front.synthetic and front.sourceDocument == "SYNTHETIC-FIXTURE"
    cov = by(report, "PLOT_COVERAGE_MAX")[0]
    assert cov.outcome == "REVIEW_REQUIRED" and "area" in cov.note  # passes, but the area definition is unreviewed
    assert cov.measured == pytest.approx(doc["areas"]["coveragePercent"])
    strict = validate_geometry(doc, app_for([*NO_HEIGHT[:3], rule("PLOT_COVERAGE_MAX", 5.0),
                                             rule("FLOOR_AREA_RATIO_MAX", 1.5)]))
    assert by(strict, "PLOT_COVERAGE_MAX")[0].outcome == "FAIL" and strict.overall == "FAILURES_FOUND"


def test_never_states_compliance_and_labels_synthetic(doc):
    report = validate_geometry(doc, app_for(NO_HEIGHT))
    assert report.overall in ("REVIEW_REQUIRED", "NO_FAILURES_IN_EVALUATED_RULES")
    assert report.syntheticEvidence and any("synthetic" in n for n in report.notices)
    assert "COMPLIANT" not in json.dumps([report.overall, *report.notices]).upper()


def test_missing_and_unresolved_evidence_are_truthful(doc):
    report = validate_geometry(doc, app_for([]))
    assert report.overall == "NOTHING_EVALUATED"
    assert {c.outcome for c in report.checks} <= {"INSUFFICIENT_EVIDENCE", "REVIEW_REQUIRED"}
    unresolved = validate_geometry(doc, app_for(NO_HEIGHT, jurisdictionId=None))
    assert all(c.outcome == "REVIEW_REQUIRED" for c in unresolved.checks if c.category.startswith("SETBACK"))


def test_height_needs_design_inputs_never_defaults(doc, engine_alternative):  # noqa: F811
    rules = [*NO_HEIGHT, rule("BUILDING_HEIGHT_MAX", 9.0)]
    h = by(validate_geometry(doc, app_for(rules)), "BUILDING_HEIGHT_MAX")[0]
    assert h.outcome == "REVIEW_REQUIRED" and h.measured is None and "design defaults" in h.note
    supplied = json.loads(upgrade_v01(engine_alternative["geometry"], site=_site(),
                                      design={"floorToFloorM": 3.0, "plinthM": 0.45, "parapetM": 0.9}).model_dump_json())
    h2 = by(validate_geometry(supplied, app_for(rules)), "BUILDING_HEIGHT_MAX")[0]
    assert h2.measured == pytest.approx(0.45 + 3.0 + 3.0 + 0.9) and h2.outcome == "REVIEW_REQUIRED"  # datum review
    low = [*NO_HEIGHT, rule("BUILDING_HEIGHT_MAX", 6.0)]
    assert by(validate_geometry(supplied, app_for(low)), "BUILDING_HEIGHT_MAX")[0].outcome == "FAIL"


def test_room_minimums_and_parking(doc):
    rules = [*NO_HEIGHT, rule("MIN_ROOM_AREA", 50.0, roomTypes=("bedroom",)),
             rule("MIN_ROOM_WIDTH", 2.0, roomTypes=("bedroom",)), rule("MIN_PARKING_SPACES", 1)]
    report = validate_geometry(doc, app_for(rules))
    types = {s["id"]: s["type"] for f in doc["floors"] for s in f["spaces"]}
    for c in by(report, "MIN_ROOM_AREA"):
        # bedrooms are measured against the bedroom rule; other rooms have no reviewed rule
        assert c.outcome == ("FAIL" if types[c.scope] == "bedroom" else "INSUFFICIENT_EVIDENCE")
    for c in by(report, "MIN_ROOM_WIDTH"):
        assert c.outcome == ("PASS" if types[c.scope] == "bedroom" else "INSUFFICIENT_EVIDENCE")
    park = by(report, "MIN_PARKING_SPACES")[0]
    assert park.outcome == "REVIEW_REQUIRED" and "not modelled" in park.note


def test_generation_drops_failing_concepts_and_reports_review():
    ok = run()
    assert ok["outcome"] == "SUCCESS" and "REGULATION_CHECKS_REVIEW_REQUIRED" in codes(ok)
    tiny_bedrooms = run(rules=[*NO_HEIGHT, rule("MIN_ROOM_AREA", 40.0, roomTypes=("bedroom",))])
    assert tiny_bedrooms["outcome"] in ("INFEASIBLE", "NEEDS_REVIEW") and tiny_bedrooms["alternatives"] == []
    assert tiny_bedrooms["reasonCode"] in ("REGULATION_CHECK_FAILED_MIN_ROOM_AREA", "INSUFFICIENT_DIVERSITY")


def test_validate_route_requires_intact_v3_document(doc):
    c = _client()
    body = {"schemaVersion": "captain-regulation-validate/3", "geometry": doc, "land": payload()["input"]["land"],
            "regulation": payload()["regulation"]}
    assert _post(c, "/internal/v3/regulations/validate", body, token=None).status_code == 401
    r = _post(c, "/internal/v3/regulations/validate", body).json()
    assert r["schemaVersion"] == "captain-regulation-validation/3"
    assert r["geometryIntegrityHash"] == doc["integrityHash"] and r["counts"]["PASS"] >= 3
    tampered = json.loads(json.dumps(doc))
    tampered["areas"]["coveragePercent"] = 1.0
    assert _post(c, "/internal/v3/regulations/validate", {**body, "geometry": tampered}).status_code == 422


# ---- setback measurement uses the real building outline, not its bounding rectangle -------------------------------
def _space(points):
    return {"polygon": [{"x": x, "y": y} for x, y in points]}


def _ground(spaces, wall=0.23):
    return {"floors": [{"level": 0, "spaces": spaces, "walls": [{"kind": "EXTERIOR", "thicknessM": wall}]}]}


L_SHAPE = _ground([_space([(0, 0), (10, 0), (10, 4), (0, 4)]), _space([(0, 4), (4, 4), (4, 10), (0, 10)])])


def test_building_outline_is_the_outer_wall_face_of_the_real_footprint_not_its_bounding_box():
    from shapely.geometry import Point

    from app.regulations.v3.validation import _outline

    outline = _outline(L_SHAPE)
    # The empty notch of an L-shaped plan is outside the building, even though it is inside the bounding rectangle.
    assert not outline.intersects(Point(8, 8))
    # A rectangle is unchanged: its outer face is the bounding rectangle grown by half the wall.
    rect = _outline(_ground([_space([(0, 0), (6, 0), (6, 5), (0, 5)])]))
    assert rect.bounds == pytest.approx((-0.115, -0.115, 6.115, 5.115))
    assert rect.area == pytest.approx(6.23 * 5.23)


def test_setback_to_an_edge_is_measured_to_the_nearest_real_wall():
    from shapely.geometry import LineString

    from app.regulations.v3.validation import _outline

    outline = _outline(L_SHAPE)
    # An edge close to the notch corner of the bounding box is far from the real building...
    near_notch = LineString([(9, 9), (11, 7)])
    assert near_notch.distance(outline) > 3.0
    # ...while an edge close to a real wall still measures the small true distance, so a genuine intrusion still fails.
    near_wall = LineString([(10.5, -2), (10.5, 6)])
    assert near_wall.distance(outline) == pytest.approx(0.385, abs=1e-6)


def test_corner_lot_with_two_road_frontages_gets_valid_alternatives_that_pass_the_setbacks():
    """The recorded failing request: 546.36 m² four-sided corner plot, two FRONT edges, 1 floor, 9 rooms, synthetic rules.

    Before the fix every concept but one was rejected after validation for SETBACK_SIDE / SETBACK_FRONT because the
    building was measured by its bounding rectangle, so the run ended as INSUFFICIENT_DIVERSITY (HTTP 422).
    """
    from pathlib import Path

    from shapely.geometry import LineString, Polygon
    from shapely.ops import unary_union

    from app.internal.generation_v3 import GenerationRunRequestV3, run_generation_v3

    request = GenerationRunRequestV3.model_validate_json((Path(__file__).parent / "corner_lot_request.json").read_text())
    document = run_generation_v3(request)
    v3 = document["v3"]
    assert v3["status"] == "SUCCESS", (v3["status"], v3.get("reasonCode"), v3.get("rejectedAfterValidation"))
    assert len(document["alternatives"]) == 3
    assert v3["rejectedAfterValidation"] == []

    # Independent check, not through the validator: every alternative really keeps its distance from each edge.
    ring = [(p.x, p.y) for p in request.input.land.boundary.exterior][:4]
    limits = {"FRONT": 3.0, "SIDE": 1.0, "REAR": 2.0}
    for alternative in document["alternatives"]:
        ground = alternative["geometry"]["floors"][0]
        footprint = unary_union([Polygon([(p["x"], p["y"]) for p in r["polygon"]]) for r in ground["rooms"]])
        outer_face = footprint.buffer(max(w["thickness"] for w in ground["walls"]) / 2, join_style="mitre")
        for i, role in enumerate(request.site.edgeRoles):
            distance = LineString([ring[i], ring[(i + 1) % len(ring)]]).distance(outer_face)
            assert distance >= limits[role] - 1e-6, (i, role, distance)
