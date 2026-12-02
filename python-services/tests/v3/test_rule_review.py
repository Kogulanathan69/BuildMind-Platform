"""WP15 rule review: structural pre-registration check of bm-rule/3.0 payloads (synthetic only under STEP 8B/G06)."""

import json

from fastapi.testclient import TestClient

from app.internal.auth import AUTH_HEADER, InternalAuth
from app.main import create_app
from app.regulations.v3.rules import check_rule_payload
from tests.v3.fixtures import rule
from tests.v3.test_generation_v3 import TOKEN


def payload(**over):
    doc = json.loads(rule("SETBACK_FRONT", 3.0, publication="UNPUBLISHED").model_dump_json())
    doc.pop("publication")
    return doc | over


def test_a_well_formed_synthetic_rule_passes_and_reports_its_identity():
    out = check_rule_payload(payload())
    assert out["valid"] and out["synthetic"] and out["ruleId"] == "SYN-SETBACK_FRONT" and out["category"] == "SETBACK_FRONT"


def test_real_rules_are_refused_under_the_hold_and_publication_is_not_author_settable():
    assert check_rule_payload(payload(synthetic=False))["errors"] == [{"code": "REAL_RULE_ACTIVATION_ON_HOLD"}]
    assert check_rule_payload(payload(publication="PUBLISHED"))["errors"][0]["code"] == "PUBLICATION_NOT_AUTHOR_SETTABLE"


def test_inconsistent_units_operators_and_missing_review_are_reported():
    bad_unit = check_rule_payload(payload(unit="percent"))
    assert not bad_unit["valid"] and bad_unit["errors"][0]["code"] == "SCHEMA_INVALID"
    no_review = payload()
    no_review.pop("review")
    assert any(e["path"] == "review" for e in check_rule_payload(no_review)["errors"])
    assert check_rule_payload([1])["errors"] == [{"code": "PAYLOAD_NOT_OBJECT"}]


def test_rule_check_route_is_authenticated():
    client = TestClient(create_app(InternalAuth.from_tokens([TOKEN])), raise_server_exceptions=False)
    assert client.post("/internal/v3/rules/check", json=payload()).status_code == 401
    res = client.post("/internal/v3/rules/check", json=payload(), headers={AUTH_HEADER: TOKEN})
    assert res.status_code == 200 and res.json()["valid"]
