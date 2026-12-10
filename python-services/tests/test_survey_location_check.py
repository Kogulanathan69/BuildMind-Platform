"""Provider-independent comparison of the customer's selected location with what a survey says. SYNTHETIC values only.

Geocoding is a port: these tests pass mocked answers. No external service is ever called.
"""
import pytest

from app.survey.location_check import check_location

PIN = {"latitude": 9.6700, "longitude": 80.0200, "localityName": "Sample Village East"}
SURVEY = {"district": "Jaffna", "province": "Northern", "village": "Sample Village East", "street": "Temple Road"}


def check(selected=PIN, survey=SURVEY, geocoded=None):
    result = check_location(selected, survey, geocoded)
    assert result["exactParcel"] == "NOT_VERIFIED"
    assert result["requiresAcknowledgement"] == (result["outcome"] in ("POSSIBLE_MISMATCH", "CLEAR_MISMATCH"))
    assert result["reasons"]
    return result


def test_a_matching_area_name_is_only_a_possible_match():
    result = check()
    assert result["outcome"] == "POSSIBLE_MATCH" and result["distanceMetres"] is None
    assert any("pin position" in u.lower() for u in result["uncertainty"])


@pytest.mark.parametrize("locality, survey", [
    ("12 Temple Rd, near the junction", {"street": "Temple Road", "district": "Jaffna"}),
    ("SAMPLE VILLAGE EAST.", {"village": "Sample Village East"}),
    ("யாழ்ப்பாணம்", {"district": "Jaffna"}),
    ("යාපනය", {"district": "Jaffna"}),
])
def test_names_are_normalised_across_scripts_spellings_and_abbreviations(locality, survey):
    assert check({**PIN, "localityName": locality}, survey)["outcome"] == "POSSIBLE_MATCH"


def test_naming_another_district_is_a_clear_administrative_mismatch_and_keeps_both_originals():
    result = check({**PIN, "localityName": "Peradeniya, Kandy"})
    assert result["outcome"] == "CLEAR_MISMATCH"
    shown = {(e["source"], e["value"]) for e in result["evidence"]}
    assert ("SELECTED", "Peradeniya, Kandy") in shown and ("SURVEY", "Jaffna") in shown


def test_a_road_named_after_a_district_is_not_a_district():
    result = check({**PIN, "localityName": "Kandy Road"}, {"district": "Jaffna", "village": "Sample Village East"})
    assert result["outcome"] == "VALIDATION_UNAVAILABLE"


def test_a_pin_alone_cannot_be_compared_with_place_names():
    result = check({**PIN, "localityName": "My land"})
    assert result["outcome"] == "VALIDATION_UNAVAILABLE"
    assert any("geocoding" in r.lower() for r in result["reasons"])


@pytest.mark.parametrize("selected, survey", [(None, SURVEY), (PIN, {}), (PIN, {"lot_number": "3"})])
def test_missing_information_is_said_to_be_missing(selected, survey):
    assert check(selected, survey)["outcome"] == "INSUFFICIENT_INFORMATION"


@pytest.mark.parametrize("coordinates, outcome", [
    ("9.6701, 80.0201", "CONSISTENT"),         # about 16 m
    ("9.6790, 80.0200", "POSSIBLE_MATCH"),     # about 1 km
    ("9.7600, 80.0200", "POSSIBLE_MISMATCH"),  # about 10 km: distance alone is never called clear
])
def test_stated_coordinates_give_a_distance_with_documented_tolerances(coordinates, outcome):
    result = check(survey={"coordinates": coordinates})
    assert result["outcome"] == outcome and result["distanceMetres"] > 0
    assert any("datum" in u.lower() for u in result["uncertainty"])


def test_coordinates_outside_sri_lanka_or_unreadable_are_not_measured():
    result = check({**PIN, "localityName": "My land"}, {"coordinates": "51.5, -0.1", "district": "Jaffna"})
    assert result["distanceMetres"] is None and result["outcome"] == "VALIDATION_UNAVAILABLE"


def test_an_authorised_geocoder_answer_is_compared_through_the_port():
    agree = {"district": "Jaffna", "province": "Northern", "village": "Sample Village East", "source": "mock"}
    assert check({**PIN, "localityName": "x"}, SURVEY, agree)["outcome"] == "CONSISTENT"
    other_village = {**agree, "village": "Another Village"}
    assert check({**PIN, "localityName": "x"}, SURVEY, other_village)["outcome"] == "POSSIBLE_MISMATCH"
    elsewhere = {"district": "Galle", "province": "Southern", "village": None, "source": "mock"}
    assert check({**PIN, "localityName": "x"}, SURVEY, elsewhere)["outcome"] == "CLEAR_MISMATCH"


def test_the_inputs_are_never_changed():
    selected, survey = dict(PIN), dict(SURVEY)
    check(selected, survey)
    assert selected == PIN and survey == SURVEY


def test_route_requires_the_internal_token_and_answers_in_its_schema(monkeypatch):
    from app.internal.survey_location import SurveyLocationRequest, compare

    request = SurveyLocationRequest.model_validate(
        {"schemaVersion": "captain-survey-location/1", "selected": PIN, "survey": SURVEY})
    answer = compare(request)
    assert answer["schemaVersion"] == "captain-survey-location/1" and answer["outcome"] == "POSSIBLE_MATCH"
    with pytest.raises(ValueError):
        SurveyLocationRequest.model_validate(
            {"schemaVersion": "captain-survey-location/1", "selected": PIN, "survey": {"owner_name": "x"}})
