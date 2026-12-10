"""The geocoding port. Nothing here touches a network: the HTTP call is injected and every test uses a canned answer."""
import json

import pytest

from app.survey import geocoder
from app.survey.location_check import check_location

GOOGLE_OK = {
    "status": "OK",
    "results": [{
        "place_id": "abc",
        "geometry": {"location_type": "ROOFTOP", "location": {"lat": 9.67, "lng": 80.0}},
        "address_components": [
            {"long_name": "Kankesanthurai Road", "types": ["route"]},
            {"long_name": "Vannarpannai", "types": ["sublocality_level_1", "sublocality"]},
            {"long_name": "Jaffna", "types": ["administrative_area_level_2"]},
            {"long_name": "Northern Province", "types": ["administrative_area_level_1"]},
        ],
    }],
}
SURVEY = {"district": "Jaffna", "province": "Northern", "village": "Vannarpannai"}
SELECTED = {"localityName": "Jaffna", "latitude": 9.67, "longitude": 80.0}


def test_nothing_is_enabled_by_default_and_no_key_means_no_geocoder():
    assert geocoder.from_environment({}) is None
    assert geocoder.from_environment({"BM_GEOCODING_PROVIDER": "google"}) is None  # provider without a key
    assert geocoder.from_environment({"BM_GEOCODING_API_KEY": "k"}) is None  # key without an explicit provider
    assert geocoder.from_environment({"BM_GEOCODING_PROVIDER": "none", "BM_GEOCODING_API_KEY": "k"}) is None


def test_the_request_carries_only_a_coordinate_pair_and_the_key_stays_out_of_logs():
    seen = []
    g = geocoder.GoogleReverseGeocoder("secret-key", lambda url: seen.append(url) or GOOGLE_OK, daily_budget=5)
    g.reverse(9.67, 80.0)
    assert len(seen) == 1
    assert "latlng=9.67%2C80.0" in seen[0] and "key=secret-key" in seen[0]
    assert "secret-key" not in repr(g) and "secret-key" not in str(g)
    assert "survey" not in seen[0].lower() and "lot" not in seen[0].lower()


def test_a_google_answer_is_reduced_to_administrative_names_and_the_precision_of_the_match():
    r = geocoder.parse_google_reverse(GOOGLE_OK)
    assert r == {"status": "OK", "district": "Jaffna", "province": "Northern Province", "village": "Vannarpannai",
                 "road": "Kankesanthurai Road", "locationType": "ROOFTOP", "source": "google"}
    assert "place_id" not in r and "latitude" not in r and "geometry" not in json.dumps(r)


@pytest.mark.parametrize("payload,status", [
    ({"status": "ZERO_RESULTS", "results": []}, "ZERO_RESULTS"),
    ({"status": "OVER_QUERY_LIMIT"}, "UNAVAILABLE"),
    ({"status": "REQUEST_DENIED", "error_message": "key"}, "UNAVAILABLE"),
    ({"unexpected": True}, "UNAVAILABLE"),
    ("not json", "UNAVAILABLE"),
])
def test_failures_are_reported_as_unavailable_and_never_raise(payload, status):
    assert geocoder.parse_google_reverse(payload)["status"] == status


def test_a_network_error_is_unavailable_not_an_exception():
    def boom(url):
        raise OSError("down")

    assert geocoder.GoogleReverseGeocoder("k", boom, daily_budget=5).reverse(9.67, 80.0)["status"] == "UNAVAILABLE"


def test_the_daily_budget_stops_paid_calls():
    calls = []
    g = geocoder.GoogleReverseGeocoder("k", lambda url: calls.append(url) or GOOGLE_OK, daily_budget=2)
    statuses = [g.reverse(9.67, 80.0)["status"] for _ in range(4)]
    assert statuses == ["OK", "OK", "UNAVAILABLE", "UNAVAILABLE"] and len(calls) == 2


def test_coordinates_outside_the_service_area_are_not_sent():
    calls = []
    g = geocoder.GoogleReverseGeocoder("k", lambda url: calls.append(url) or GOOGLE_OK, daily_budget=5)
    assert g.reverse(51.5, -0.1)["status"] == "UNAVAILABLE" and calls == []


# ------------------------------------------------------------------ outcomes with a mocked geocoder answer

def _mock(**over):
    return {"status": "OK", "district": "Jaffna", "province": "Northern", "village": "Vannarpannai",
            "road": None, "locationType": "ROOFTOP", "source": "mock", **over}


def test_a_precise_agreement_is_administratively_consistent():
    r = check_location(SELECTED, SURVEY, _mock())
    assert r["outcome"] == "CONSISTENT" and r["exactParcel"] == "NOT_VERIFIED"


def test_an_agreement_that_rests_on_an_approximate_geocode_says_so():
    r = check_location(SELECTED, SURVEY, _mock(locationType="APPROXIMATE"))
    assert r["outcome"] == "APPROXIMATE_CONSISTENT" and r["requiresAcknowledgement"] is False
    assert any("approximate" in u.lower() for u in r["uncertainty"])


def test_a_different_district_is_still_a_clear_administrative_mismatch():
    r = check_location(SELECTED, SURVEY, _mock(district="Galle", province="Southern", village=None))
    assert r["outcome"] == "CLEAR_MISMATCH" and r["requiresAcknowledgement"] is True


def test_a_different_village_in_the_same_district_is_only_a_possible_mismatch():
    r = check_location(SELECTED, SURVEY, _mock(village="Another Village"))
    assert r["outcome"] == "POSSIBLE_MISMATCH"


def test_an_unreachable_geocoder_is_reported_as_such_and_proves_nothing():
    r = check_location({"localityName": "My land", "latitude": 9.67, "longitude": 80.0}, SURVEY, {"status": "UNAVAILABLE"})
    assert r["outcome"] == "GEOCODING_UNAVAILABLE"
    assert any("could not be reached" in u for u in r["uncertainty"])


def test_an_unreachable_geocoder_does_not_hide_what_the_names_already_show():
    r = check_location({"localityName": "Jaffna", "latitude": 9.67, "longitude": 80.0}, SURVEY, {"status": "UNAVAILABLE"})
    assert r["outcome"] == "POSSIBLE_MATCH"
    assert any("could not be reached" in u for u in r["uncertainty"])


def test_no_result_for_the_pin_is_not_a_mismatch():
    r = check_location({"localityName": "My land", "latitude": 9.67, "longitude": 80.0}, SURVEY, {"status": "ZERO_RESULTS"})
    assert r["outcome"] == "GEOCODING_UNAVAILABLE" and "CLEAR" not in r["outcome"]


def test_the_pin_is_never_moved_and_the_inputs_are_unchanged():
    selected, survey, answer = dict(SELECTED), dict(SURVEY), _mock(district="Galle", province="Southern")
    check_location(selected, survey, answer)
    assert selected == SELECTED and survey == SURVEY
