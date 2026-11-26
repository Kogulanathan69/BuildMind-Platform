"""HTTP tests and an explicit synthetic-only loopback demonstration factory."""

from dataclasses import replace
from datetime import datetime, timedelta, timezone
from hashlib import sha256
import json
import os
from uuid import UUID

from fastapi.testclient import TestClient
import pytest

from app.geometry.footprint.parcel import ConfirmedMetricParcel
from app.validation import evidence_provider
from app.validation.evidence_provider import CandidateSnapshot, ProviderUnavailable, REQUEST_VERSION
from app.validation.isolated_http import ROUTE, TOKEN_HEADER, create_validation_app

PROJECT, PLAN, LAND, REQUIREMENTS, FRAME, CANDIDATE = [UUID(int=i) for i in range(1, 7)]
CRS = ("EPSG:4326", "EPSG:32644")
TEST_TOKEN = "LocalValidationTestOnly00000000000"


def point(x, y):
    return {"x": x, "y": y}


def ring(low, high):
    return [point(low, low), point(high, low), point(high, high), point(low, high), point(low, low)]


def fixture():
    coordinate_system = {
        "type": "localCartesian", "unit": "m", "origin": point(0, 0),
        "xDirection": "right", "yDirection": "up",
    }
    parcel = ConfirmedMetricParcel(
        projectId=PROJECT, landRevisionId=LAND,
        land={
            "schemaVersion": "metric-land/0.1-draft", "coordinateSystem": coordinate_system,
            "boundary": {"exterior": ring(0, 20)},
        },
    )
    ids = [str(UUID(int=i)) for i in range(10, 14)]
    vertices = ring(2, 5)
    geometry = {
        "schemaVersion": "0.1-draft", "projectId": str(PROJECT), "planId": str(PLAN),
        "landRevisionId": str(LAND), "requirementsRevisionId": str(REQUIREMENTS),
        "coordinateSystem": coordinate_system,
        "floors": [{
            "id": str(UUID(int=20)), "level": 0,
            "rooms": [{"id": str(UUID(int=21)), "name": "Synthetic room", "type": "living",
                       "polygon": vertices, "wallIds": ids}],
            "walls": [{"id": identifier, "start": start, "end": end, "thickness": 0.1}
                      for identifier, start, end in zip(ids, vertices, vertices[1:])],
        }],
    }
    payload = {
        "schemaVersion": REQUEST_VERSION, "projectId": str(PROJECT), "planId": str(PLAN),
        "candidateId": str(CANDIDATE), "landRevisionId": str(LAND),
        "requirementsRevisionId": str(REQUIREMENTS), "frameId": str(FRAME),
        "sourceCrs": CRS[0], "calculationCrs": CRS[1],
    }
    association = ((0, 0), (20, 0), (20, 20), (0, 20), (0, 0))
    snapshot = CandidateSnapshot(
        parcel, PLAN, CANDIDATE, REQUIREMENTS, FRAME, *CRS, "synthetic-loopback-frame",
        b"", tuple((UUID(int=100+i), start, end)
                   for i, (start, end) in enumerate(zip(association, association[1:]))),
        datetime.now(timezone.utc) + timedelta(minutes=10),
    )
    return snapshot, payload, geometry


def bind(snapshot, payload, geometry):
    encoded = json.dumps(geometry, separators=(",", ":"))
    body = {**payload, "geometryJson": encoded, "geometryHash": sha256(encoded.encode()).hexdigest()}
    return replace(snapshot, geometry_bytes=encoded.encode()), body


def client_for(snapshot, token=TEST_TOKEN):
    def resolve(project, plan, candidate):
        if (project, plan, candidate) == (PROJECT, PLAN, CANDIDATE):
            return snapshot
        return None

    return TestClient(create_validation_app(token, resolve), headers={TOKEN_HEADER: token})


def create_demo_app():
    """Loopback-only synthetic app, enabled explicitly by running this factory."""
    snapshot, payload, geometry = fixture()
    snapshot, _ = bind(snapshot, payload, geometry)
    return client_for(snapshot, os.environ["BUILDMIND_M6_LOCAL_TOKEN"]).app


@pytest.fixture
def case():
    snapshot, body = bind(*fixture())
    return client_for(snapshot), body


def test_valid_geometry_and_authoritative_bindings(case):
    client, body = case
    response = client.post(ROUTE, json=body)
    assert response.status_code == 200
    result = response.json()
    assert UUID(result["validationId"]).int
    assert result["validatorVersion"] and result["schemaVersion"].endswith("isolated")
    for key in ("geometryHash", "projectId", "planId", "candidateId", "landRevisionId",
                "requirementsRevisionId", "frameId", "sourceCrs", "calculationCrs"):
        assert result[key] == body[key]
    assert result["frameProvenance"] == "synthetic-loopback-frame"
    assert result["geometryValid"] is True and result["hasBlockingIssues"] is True
    assert datetime.fromisoformat(result["validatedAtUtc"]) < datetime.fromisoformat(result["expiresAtUtc"])


def test_invalid_polygon():
    snapshot, payload, geometry = fixture()
    vertices = geometry["floors"][0]["rooms"][0]["polygon"]
    geometry["floors"][0]["rooms"][0]["polygon"] = [vertices[i] for i in (0, 2, 1, 3, 0)]
    snapshot, body = bind(snapshot, payload, geometry)
    response = client_for(snapshot).post(ROUTE, json=body)
    assert response.status_code == 200
    assert response.json()["geometryValid"] is False
    assert response.json()["diagnostics"][0]["code"] == "ROOM_POLYGON_INVALID"


@pytest.mark.parametrize("field", ["sourceCrs", "calculationCrs", "frameId", "candidateId"])
def test_missing_fields(case, field):
    client, body = case
    del body[field]
    assert client.post(ROUTE, json=body).status_code == 422


@pytest.mark.parametrize(("field", "code"), [
    ("frameId", "COORDINATE_FRAME_MISMATCH"),
    ("landRevisionId", "LAND_REVISION_STALE"),
    ("requirementsRevisionId", "REQUIREMENTS_REVISION_STALE"),
    ("geometryHash", "GEOMETRY_HASH_MISMATCH"),
])
def test_mismatched_binding(case, field, code):
    client, body = case
    body[field] = "0" * 64 if field == "geometryHash" else str(UUID(int=990))
    response = client.post(ROUTE, json=body)
    assert (response.status_code, response.json()["code"]) == (409, code)


def test_same_candidate_cannot_validate_rewritten_exact_bytes(case):
    client, body = case
    assert client.post(ROUTE, json=body).status_code == 200
    body["geometryJson"] += " "
    body["geometryHash"] = sha256(body["geometryJson"].encode()).hexdigest()
    response = client.post(ROUTE, json=body)
    assert (response.status_code, response.json()["code"]) == (409, "CANDIDATE_GEOMETRY_CHANGED")


def test_missing_requirements(case):
    client, body = case
    result = client.post(ROUTE, json=body).json()
    assert result["requirementsMatch"] is None and result["hasBlockingIssues"] is True
    assert "REQUIREMENTS_UNCHECKED" in {item["code"] for item in result["diagnostics"]}


def test_missing_regulatory_evidence(case):
    client, body = case
    result = client.post(ROUTE, json=body).json()
    assert result["regulatoryEvidenceStatus"] == "MISSING" and result["ruleSetVersion"] is None
    assert "REGULATORY_EVIDENCE_MISSING" in {item["code"] for item in result["diagnostics"]}


def test_provider_unavailable_and_diagnostics_safe(case):
    _, body = case

    def unavailable(*_):
        raise ProviderUnavailable("synthetic-private-provider-detail")

    client = TestClient(create_validation_app(TEST_TOKEN, unavailable), headers={TOKEN_HEADER: TEST_TOKEN})
    response = client.post(ROUTE, json=body)
    assert response.status_code == 503
    assert response.json() == {"code": "VALIDATION_PROVIDER_UNAVAILABLE", "diagnostics": []}


@pytest.mark.parametrize("invalid", ["not-a-uuid", str(UUID(int=0))])
def test_invalid_uuid_does_not_echo(case, invalid):
    client, body = case
    body["candidateId"] = invalid
    response = client.post(ROUTE, json=body)
    assert response.status_code == 422 and invalid not in response.text


def test_duplicate_envelope_json(case):
    client, body = case
    raw = json.dumps(body)
    raw = raw[:-1] + ', "candidateId":"also-private"}'
    response = client.post(ROUTE, content=raw, headers={"Content-Type": "application/json"})
    assert response.status_code == 400 and "also-private" not in response.text


def test_duplicate_geometry_json():
    snapshot, payload, geometry = fixture()
    encoded = json.dumps(geometry)[:-1] + ', "floors":[]}'
    snapshot = replace(snapshot, geometry_bytes=encoded.encode())
    response = client_for(snapshot).post(ROUTE, json={
        **payload, "geometryJson": encoded, "geometryHash": sha256(encoded.encode()).hexdigest(),
    })
    assert (response.status_code, response.json()["code"]) == (422, "GEOMETRY_SCHEMA_INVALID")


def test_unsupported_geometry_schema():
    snapshot, payload, geometry = fixture()
    geometry["schemaVersion"] = "private-unsupported-schema"
    snapshot, body = bind(snapshot, payload, geometry)
    response = client_for(snapshot).post(ROUTE, json=body)
    assert response.status_code == 422 and geometry["schemaVersion"] not in response.text


def test_missing_edge_association():
    snapshot, body = bind(*fixture())
    response = client_for(replace(snapshot, exterior_edges=snapshot.exterior_edges[:-1])).post(ROUTE, json=body)
    assert (response.status_code, response.json()["code"]) == (503, "EDGE_ASSOCIATION_UNAVAILABLE")


def test_expired_snapshot():
    snapshot, body = bind(*fixture())
    expired = replace(snapshot, expires_at=datetime.now(timezone.utc) - timedelta(seconds=1))
    response = client_for(expired).post(ROUTE, json=body)
    assert (response.status_code, response.json()["code"]) == (409, "VALIDATION_SNAPSHOT_EXPIRED")


def test_snapshot_expires_before_evidence_is_issued(monkeypatch):
    snapshot, body = bind(*fixture())
    times = iter((snapshot.expires_at - timedelta(seconds=1), snapshot.expires_at))
    monkeypatch.setattr(evidence_provider, "utc_now", lambda: next(times))
    response = client_for(snapshot).post(ROUTE, json=body)
    assert (response.status_code, response.json()["code"]) == (409, "VALIDATION_SNAPSHOT_EXPIRED")


def test_unrelated_candidate_is_not_found(case):
    client, body = case
    body["candidateId"] = str(UUID(int=200))
    assert client.post(ROUTE, json=body).status_code == 404


def test_auth_required(case):
    client, body = case
    client.headers.pop(TOKEN_HEADER)
    assert client.post(ROUTE, json=body).status_code == 401
    assert client.post(ROUTE, json=body, headers={TOKEN_HEADER: "incorrect"}).status_code == 401


def test_geometry_outside_parcel():
    snapshot, payload, geometry = fixture()
    geometry["floors"][0]["rooms"][0]["polygon"] = ring(21, 23)
    snapshot, body = bind(snapshot, payload, geometry)
    result = client_for(snapshot).post(ROUTE, json=body).json()
    assert result["geometryValid"] is False and result["diagnostics"][0]["code"] == "GEOMETRY_OUTSIDE_PARCEL"


def test_unsupported_scope_is_unchecked():
    snapshot, payload, geometry = fixture()
    geometry["floors"][0]["level"] = 1
    snapshot, body = bind(snapshot, payload, geometry)
    result = client_for(snapshot).post(ROUTE, json=body).json()
    assert result["geometryValid"] is None and result["hasBlockingIssues"] is True


def test_request_limits_and_public_health(case):
    client, body = case
    assert client.get("/health").status_code == 200
    assert client.post(ROUTE, content="not JSON").status_code == 415
    body["geometryJson"] += " " * 65536
    assert client.post(ROUTE, json=body).status_code == 413


def test_openapi_and_swagger(case):
    client, _ = case
    operation = client.get("/openapi.json").json()["paths"][ROUTE]["post"]
    assert operation["security"] == [{"InternalToken": []}]
    assert "geometryJson" in operation["requestBody"]["content"]["application/json"]["schema"]["required"]
    assert client.get("/docs").status_code == 200
