from datetime import date

import pytest
from pydantic import ValidationError

from app.regulations.v3 import ProjectContext, authoritative_rules, resolve_applicability
from tests.v3.fixtures import JURISDICTION, ON_DATE, full_synthetic_set, rule


def ctx(**kw) -> ProjectContext:
    return ProjectContext(**{"jurisdictionId": JURISDICTION, "onDate": ON_DATE, **kw})


# ---------------------------------------------------------------- rule model / publication gate
def test_rule_rejects_wrong_unit_and_operator():
    with pytest.raises(ValidationError):
        rule("SETBACK_FRONT", 3.0).model_copy(update={}).model_validate(
            {**rule("SETBACK_FRONT", 3.0).model_dump(), "unit": "percent"}
        )
    with pytest.raises(ValidationError):
        rule("PLOT_COVERAGE_MAX", 60).model_validate({**rule("PLOT_COVERAGE_MAX", 60).model_dump(), "operator": ">="})


def test_rule_requires_approved_review_record():
    data = rule("SETBACK_FRONT", 3.0).model_dump()
    data["review"]["status"] = "PENDING"
    with pytest.raises(ValidationError):
        rule("SETBACK_FRONT", 3.0).model_validate(data)


def test_coverage_outside_percent_range_is_rejected():
    with pytest.raises(ValidationError):
        rule("PLOT_COVERAGE_MAX", 140)


def test_real_rules_are_refused_while_8b_hold_is_in_force():
    real = rule("SETBACK_FRONT", 3.0, synthetic=False, rule_id="REAL-1")
    usable, refused = authoritative_rules([real])
    assert usable == ()
    assert refused[0].reason == "REAL_RULE_ACTIVATION_NOT_AUTHORISED"
    usable, _ = authoritative_rules([real], real_rule_activation_authorised=True)
    assert usable == (real,)


def test_unpublished_rules_are_refused():
    usable, refused = authoritative_rules([rule("SETBACK_FRONT", 3.0, publication="UNPUBLISHED")])
    assert usable == () and refused[0].reason == "NOT_PUBLISHED"


def test_only_latest_published_version_survives():
    v1 = rule("SETBACK_FRONT", 3.0, version=1)
    v2 = rule("SETBACK_FRONT", 4.0, version=2)
    usable, refused = authoritative_rules([v2, v1])
    assert usable == (v2,)
    assert [(r.version, r.reason) for r in refused] == [(1, "SUPERSEDED_VERSION")]


# ---------------------------------------------------------------- applicability
def test_full_synthetic_set_resolves_every_envelope_category():
    usable, _ = authoritative_rules(full_synthetic_set())
    result = resolve_applicability(usable, ctx())
    for category in ("SETBACK_FRONT", "SETBACK_REAR", "SETBACK_SIDE", "PLOT_COVERAGE_MAX", "FLOOR_AREA_RATIO_MAX"):
        assert result.get(category).status == "APPLICABLE"
    assert result.syntheticOnly is True


def test_unconfirmed_jurisdiction_resolves_nothing():
    usable, _ = authoritative_rules(full_synthetic_set())
    result = resolve_applicability(usable, ctx(jurisdictionId=None))
    assert {r.status for r in result.resolutions.values()} == {"UNRESOLVED"}
    assert result.get("SETBACK_FRONT").missingFacts == ("jurisdictionId",)


def test_other_jurisdiction_is_insufficient_evidence_not_unrestricted():
    usable, _ = authoritative_rules(full_synthetic_set())
    result = resolve_applicability(usable, ctx(jurisdictionId="SOMEWHERE-ELSE"))
    assert result.get("SETBACK_FRONT").status == "INSUFFICIENT_EVIDENCE"
    assert result.get("SETBACK_FRONT").rule is None


def test_missing_context_fact_is_unresolved_and_named():
    usable, _ = authoritative_rules([rule("SETBACK_FRONT", 6.0, roadClasses=("CLASS-A",))])
    result = resolve_applicability(usable, ctx())
    assert result.get("SETBACK_FRONT").status == "UNRESOLVED"
    assert result.get("SETBACK_FRONT").missingFacts == ("roadClass",)
    assert resolve_applicability(usable, ctx(roadClass="CLASS-A")).get("SETBACK_FRONT").status == "APPLICABLE"
    assert resolve_applicability(usable, ctx(roadClass="CLASS-B")).get("SETBACK_FRONT").status == "INSUFFICIENT_EVIDENCE"


def test_disagreeing_rules_are_a_conflict_never_a_choice():
    usable, _ = authoritative_rules(
        [rule("SETBACK_FRONT", 3.0, rule_id="SYN-A"), rule("SETBACK_FRONT", 4.5, rule_id="SYN-B")]
    )
    res = resolve_applicability(usable, ctx()).get("SETBACK_FRONT")
    assert res.status == "CONFLICT" and res.rule is None and len(res.candidates) == 2


def test_agreeing_duplicate_rules_are_applicable():
    usable, _ = authoritative_rules(
        [rule("SETBACK_FRONT", 3.0, rule_id="SYN-A"), rule("SETBACK_FRONT", 3.0, rule_id="SYN-B")]
    )
    assert resolve_applicability(usable, ctx()).get("SETBACK_FRONT").status == "APPLICABLE"


def test_floor_range_and_effective_dates():
    usable, _ = authoritative_rules([rule("BUILDING_HEIGHT_MAX", 9.0, minFloors=1, maxFloors=2)])
    assert resolve_applicability(usable, ctx()).get("BUILDING_HEIGHT_MAX").missingFacts == ("floors",)
    assert resolve_applicability(usable, ctx(floors=2)).get("BUILDING_HEIGHT_MAX").status == "APPLICABLE"
    assert resolve_applicability(usable, ctx(floors=3)).get("BUILDING_HEIGHT_MAX").status == "INSUFFICIENT_EVIDENCE"
    early = ctx(onDate=date(2019, 6, 1), floors=2)
    assert resolve_applicability(usable, early).get("BUILDING_HEIGHT_MAX").status == "INSUFFICIENT_EVIDENCE"


def test_exceptions_flag_professional_review():
    usable, _ = authoritative_rules([rule("SETBACK_SIDE", 1.0, exceptions=("Corner plots",))])
    res = resolve_applicability(usable, ctx()).get("SETBACK_SIDE")
    assert res.status == "APPLICABLE" and res.requiresProfessionalReview


def test_explicit_not_applicable_and_room_scoped_rules():
    usable, _ = authoritative_rules(
        [rule("MIN_ROOM_AREA", 9.0, roomTypes=("bedroom",)), rule("MIN_PARKING_SPACES", 1)]
    )
    result = resolve_applicability(usable, ctx(), room_types=("bedroom", "kitchen"),
                                   not_applicable=("MIN_PARKING_SPACES",))
    assert result.get("MIN_PARKING_SPACES").status == "NOT_APPLICABLE"
    assert result.roomResolutions[("MIN_ROOM_AREA", "bedroom")].status == "APPLICABLE"
    assert result.roomResolutions[("MIN_ROOM_AREA", "kitchen")].status == "INSUFFICIENT_EVIDENCE"


# ---------------------------------------------------------------- legacy evaluator: no invented height default
def test_legacy_height_check_never_assumes_a_storey_height():
    from app.regulations.applicability_evaluator import check_land_program_applicability
    from app.regulations.constraint_resolver import resolve_constraint_gaps
    from app.regulations.contracts import ApplicableRegulatoryConstraints

    c = ApplicableRegulatoryConstraints(jurisdictionId="Synthetic Council", maxBuildingHeightM=5.0)
    codes, _ = check_land_program_applicability(
        land_area_m2=300, buildable_area_m2=200, ground_required_m2=50, total_required_m2=100,
        floor_count=3, constraints=c,
    )
    assert "BUILDING_HEIGHT_EXCEEDED" not in codes  # not evaluated: floor height unknown
    assert "REGULATION_REVIEW_REQUIRED" in resolve_constraint_gaps(c)
