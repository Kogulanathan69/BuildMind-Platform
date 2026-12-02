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
