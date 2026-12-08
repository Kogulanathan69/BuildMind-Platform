"""WP01: provider-independent GIS — capability reporting, authoritative measurement, land integrity."""
import json

import pytest
from fastapi.testclient import TestClient

from app.gis.measure import haversine_m, measure_ring, provider_change_is_safe
from app.gis.providers import capabilities
from app.geometry.land.validation import LandGeometryError
from app.internal.auth import AUTH_HEADER, InternalAuth
from app.main import create_app
from tests.v3.test_generation_v3 import TOKEN

RING = [(79.8600, 6.9200), (79.8606, 6.9200), (79.8606, 6.9205), (79.8600, 6.9205), (79.8600, 6.9200)]
METRIC = "EPSG:5235"  # Sri Lanka grid (SLD99), the project's calculation CRS in these tests


def client():
    return TestClient(create_app(InternalAuth.from_tokens([TOKEN])), raise_server_exceptions=False)


def test_capabilities_report_what_a_provider_can_actually_do():
    mapbox = capabilities("mapbox")
    assert mapbox["availability"] == "READY"
    assert "satelliteImagery" in mapbox["capabilities"] and "reverseGeocode" in mapbox["capabilities"]
    test = capabilities("test")
    assert test["availability"] == "READY" and "satelliteImagery" not in test["capabilities"]


def test_google_maps_is_reported_as_on_hold_with_no_capability():
    google = capabilities("google")
    assert google["availability"] == "ON_HOLD" and google["capabilities"] == []
    assert "on hold" in google["note"].lower()
    assert capabilities("mapbox")["holds"] == ["google"]


def test_an_unknown_provider_is_not_quietly_replaced_by_a_working_one():
    unknown = capabilities("acme-maps")
    assert unknown["provider"] == "unknown" and unknown["availability"] == "UNAVAILABLE"
    assert unknown["capabilities"] == [] and unknown["configuredName"] == "acme-maps"


def test_measurement_comes_from_the_confirmed_boundary_and_says_it_is_not_a_survey():
    measured = measure_ring(RING, "EPSG:4326", METRIC)
    assert measured["areaM2"] > 3000 and measured["perimeterM"] > 200
    assert measured["calculationCrs"].endswith("5235") or "5235" in measured["calculationCrs"]
    assert measured["provenance"] == "COMPUTED_FROM_CONFIRMED_BOUNDARY" and measured["surveyVerified"] is False
    assert len(measured["metricExterior"]) == len(RING)


def test_changing_the_map_provider_cannot_change_a_confirmed_parcel():
    proof = provider_change_is_safe(RING, "EPSG:4326", METRIC, providers=("mapbox", "test", "google"))
    assert proof["unchanged"] and len(set(proof["digests"].values())) == 1


def test_an_unsupported_coordinate_system_is_an_error_not_a_silent_reprojection():
    with pytest.raises(LandGeometryError):
        measure_ring(RING, "EPSG:4326", "EPSG:4326")  # geographic CRS cannot be the calculation CRS
    with pytest.raises(LandGeometryError):
        measure_ring(RING, "not-a-crs", METRIC)


def test_distance_between_two_points_is_metric_and_symmetric():
    a, b = (79.86, 6.92), (79.8606, 6.9205)
    assert haversine_m(a, b) == pytest.approx(haversine_m(b, a))
    assert 60 < haversine_m(a, b) < 120


def test_gis_routes_are_authenticated_and_answer_the_contract():
    c = client()
    assert c.get("/internal/v3/gis/capabilities?provider=mapbox").status_code == 401
    res = c.get("/internal/v3/gis/capabilities?provider=google", headers={AUTH_HEADER: TOKEN})
    assert res.status_code == 200 and res.json()["availability"] == "ON_HOLD"

    body = {"exterior": [{"lng": lng, "lat": lat} for lng, lat in RING], "calculationCrs": METRIC}
    assert c.post("/internal/v3/gis/measure", json=body).status_code == 401
    res = c.post("/internal/v3/gis/measure", json=body, headers={AUTH_HEADER: TOKEN})
    assert res.status_code == 200
    doc = res.json()
    assert doc["schemaVersion"] == "bm-gis-measure/1" and doc["providerIndependence"]["unchanged"]
    bad = c.post("/internal/v3/gis/measure", json={"exterior": []}, headers={AUTH_HEADER: TOKEN})
    assert bad.status_code == 422
