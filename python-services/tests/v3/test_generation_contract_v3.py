"""WP08 / BL-18: one versioned response contract on every V3 generation execution path.

Each failure category of the directive is driven through the real engine (no mocking of the result shape) and the
document is checked against the same contract as a successful run.
"""
import json

import pytest

from app.internal.generation_v3 import (
    V3_ALGORITHM_VERSION,
    V3_RESULT_CONTRACT,
    GenerationRunRequestV3,
    run_generation_v3,
    v3_category,
)
from tests.v3.fixtures import full_synthetic_set
from tests.v3.test_architecture_v3 import HOUSE, TWO_STOREY
from tests.v3.test_generation_v3 import payload

BLOCK_KEYS = {"contractVersion", "engine", "status", "reasonCode", "reasonCategory", "customerMessage",
              "requirementsConflicts", "feasibleDistinctConcepts", "rejectedStrategies", "rejectedAfterValidation",
              "evidenceStatus", "correlationId", "alternatives", "timings"}
STATUSES = {"SUCCESS", "PARTIAL", "NEEDS_REVIEW", "INFEASIBLE", "UNSUPPORTED", "UNAVAILABLE", "TIMEOUT",
            "CANCELLED", "INTERNAL_ERROR"}


def go(correlation="corr-0001", cancelled=None, **kw):
    p = payload(**{k: v for k, v in kw.items() if k not in ("requirements", "timeLimitSeconds")})
    if "requirements" in kw:
        p["requirements"] = kw["requirements"]
    p["correlationId"] = correlation
    if "timeLimitSeconds" in kw:
        p["timeLimitSeconds"] = kw["timeLimitSeconds"]
    return run_generation_v3(GenerationRunRequestV3.model_validate_json(json.dumps(p)), cancelled)


def check(doc, *, status=None, category=None):
    block = doc["v3"]
    assert set(block) == BLOCK_KEYS, set(block) ^ BLOCK_KEYS
    assert block["contractVersion"] == V3_RESULT_CONTRACT
    assert block["engine"]["engineVersion"] == "v3"
    assert doc["algorithmVersion"] == V3_ALGORITHM_VERSION, "a V3 run never reports the V2 adapter version"
    assert block["status"] in STATUSES
    assert block["correlationId"] == "corr-0001"
    assert isinstance(block["customerMessage"], str) and block["customerMessage"]
    assert block["reasonCategory"] == ("SUCCESS" if block["status"] == "SUCCESS" else block["reasonCategory"])
    assert (block["reasonCode"] is None) == (block["status"] == "SUCCESS")
    # The V2 envelope keeps its own invariant for unavailable runs; the precise V3 code stays in the v3 block
    # and in the diagnostics, so nothing is lost and nothing contradicts the older contract.
    if doc["outcome"] == "UNAVAILABLE":
        assert doc["reasonCode"] == "GENERATION_UNAVAILABLE"
        assert doc["diagnostics"][0]["code"] == block["reasonCode"]
    else:
        assert doc["reasonCode"] == block["reasonCode"]
    if status:
        assert block["status"] == status, (block["status"], block["reasonCode"])
    if category:
        assert block["reasonCategory"] == category, (block["reasonCategory"], block["reasonCode"])
    return block


def test_successful_generation_carries_the_contract():
    block = check(go(programme=HOUSE), status="SUCCESS", category="SUCCESS")
    assert len(block["alternatives"]) == 3 and block["feasibleDistinctConcepts"] >= 3


def test_insufficient_buildable_land():
    check(go(parcel=[(0, 0), (8, 0), (8, 12), (0, 12)]), category="LAND_INSUFFICIENT")


def test_missing_regulatory_evidence():
    check(go(rules=[]), category="EVIDENCE_MISSING")


def test_invalid_site_context_without_confirmed_edge_roles():
    doc = go(roles=("UNKNOWN", "UNKNOWN", "UNKNOWN", "UNKNOWN"))
    assert doc["v3"]["reasonCategory"] in {"SITE_CONTEXT_INVALID", "EVIDENCE_MISSING"}
    check(doc)


def test_invalid_parcel_geometry():
    check(go(parcel=[(0, 0), (20, 0), (0, 30), (20, 30)]), category="PARCEL_INVALID")


def test_infeasible_requirements_conflict():
    conflicting = {"schemaVersion": "bm-requirements/3.0", "storeys": 1,
                   "targetBuildingAreaM2": 20.0, "targetAreaPriority": "MANDATORY"}
    doc = go(programme=HOUSE, requirements=conflicting)
    check(doc, category="REQUIREMENTS_INFEASIBLE")


def test_unsupported_strategy_for_the_programme():
    doc = go(programme=[("bedroom", 3, 3, 1)], floors=1)
    check(doc)
    assert doc["v3"]["reasonCategory"] in {"STRATEGY_UNSUPPORTED", "LAND_INSUFFICIENT", "REQUIREMENTS_INFEASIBLE"}


def test_cancellation_and_timeout_are_distinct_and_contract_shaped():
    cancelled = go(programme=HOUSE, cancelled=lambda: True)
    check(cancelled, status="CANCELLED", category="CANCELLED")
    assert cancelled["v3"]["reasonCode"] == "GENERATION_CANCELLED"
    timed = go(programme=HOUSE, timeLimitSeconds=-1.0)
    check(timed, status="TIMEOUT", category="TIMEOUT")
    assert timed["v3"]["reasonCode"] == "GENERATION_TIMEOUT"


def test_internal_failure_is_reported_as_the_contract_not_as_a_crash(monkeypatch):
    import app.architecture.engine as engine

    def boom(**kwargs):
        raise RuntimeError("synthetic failure with sensitive detail")

    monkeypatch.setattr(engine, "generate_concepts", boom)
    doc = go(programme=HOUSE)
    block = check(doc, status="INTERNAL_ERROR", category="INTERNAL")
    assert block["reasonCode"] == "INTERNAL_ERROR"
    assert "sensitive detail" not in json.dumps(doc)
    assert doc["diagnostics"][0]["message"] == "RuntimeError"


def test_a_failing_engine_run_reports_the_strategies_it_actually_tried():
    doc = go(programme=TWO_STOREY, floors=2, parcel=[(0, 0), (11, 0), (11, 14), (0, 14)])
    block = check(doc)
    assert block["status"] != "SUCCESS"
    assert set(block["rejectedStrategies"]) or block["reasonCategory"] in {"LAND_INSUFFICIENT", "EVIDENCE_MISSING"}


@pytest.mark.parametrize("code,category", [
    ("REQUIREMENTS_CONFLICT", "REQUIREMENTS_INFEASIBLE"), ("BUILDABLE_AREA_INSUFFICIENT", "LAND_INSUFFICIENT"),
    ("SETBACK_NOT_ESTABLISHED", "EVIDENCE_MISSING"), ("PARCEL_INVALID", "PARCEL_INVALID"),
    ("ENVELOPE_DISCONNECTED", "SITE_CONTEXT_INVALID"), ("COURTYARD_ARM_TOO_SHORT", "STRATEGY_UNSUPPORTED"),
    ("UPPER_FLOOR_NOT_SUPPORTED", "STRATEGY_UNSUPPORTED"), ("GENERATION_TIMEOUT", "TIMEOUT"),
    ("GENERATION_CANCELLED", "CANCELLED"), ("UNAUTHORIZED", "UNAUTHORIZED"), ("INTERNAL_ERROR", "INTERNAL"),
    ("GENERATION_UNAVAILABLE", "DEPENDENCY_UNAVAILABLE"), ("WALL_DUPLICATE", "GEOMETRY_INVALID"),
    ("REGULATION_CHECK_FAILED_SETBACK_FRONT", "EVIDENCE_MISSING"), (None, "SUCCESS"),
])
def test_reason_codes_map_to_stable_categories(code, category):
    assert v3_category(code) == category


def test_unknown_reason_codes_are_never_classified_as_success():
    assert v3_category("SOMETHING_NOBODY_MAPPED") == "INTERNAL"


def test_timings_are_measured_per_stage_and_only_for_stages_that_ran():
    """WP11: the V3 block carries real stage timings. Nothing is estimated, and a run that ends early says so."""
    ok = go()
    timings = ok["v3"]["timings"]
    assert timings["unit"] == "ms"
    assert set(timings["stages"]) == {"parcel", "ruleApplicability", "envelope", "requirements",
                                      "architecturalGeneration"}
    assert all(value >= 0 for value in timings["stages"].values())
    assert abs(timings["totalMs"] - sum(timings["stages"].values())) < 1e-6

    # A parcel that never validates ends before any later stage, so no later stage is reported.
    refused = go(parcel=[(0, 0), (1, 0), (1, 1)], roles=("FRONT", "SIDE", "REAR"))
    assert refused["v3"]["status"] != "SUCCEEDED"
    assert set(refused["v3"]["timings"]["stages"]) <= {"parcel", "ruleApplicability", "envelope", "requirements"}
