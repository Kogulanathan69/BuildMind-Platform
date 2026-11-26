import json
import asyncio
from hashlib import sha256
from pathlib import Path
from uuid import UUID, uuid4

from fastapi.testclient import TestClient
from shapely.geometry import Polygon, box

from app.validation.evidence_provider import (
    ResolvedCandidateSnapshot,
    ResolvedConfirmedLand,
    TrustedValidationDependencies,
)
from app.validation.geometry_hash import compute_geometry_hash
from app.validation.isolated_http import (
    AUTH_HEADER,
    InternalAuth,
    SnapshotUnavailable,
    create_validation_app,
)
from app.geometry.containment import MetricGeometryInput


TOKEN = "synthetic-internal-token-0123456789abcdef"
FIXTURE = Path(__file__).parents[1] / "m3_plan_contract" / "fixtures" / "advanced_geometry_cases.json"


def _snapshot() -> ResolvedCandidateSnapshot:
    plan = json.loads(FIXTURE.read_text(encoding="utf-8"))["baseSharedWallPlan"]
    geometry_json = json.dumps(plan, separators=(",", ":"))
    land_document = {
        "projectId": plan["projectId"],
        "landRevisionId": plan["landRevisionId"],
        "coordinateFrameId": "synthetic-frame-v1",
        "geometry": {
            "type": "Polygon",
            "coordinates": [[[-1, -1], [9, -1], [9, 4], [-1, 4], [-1, -1]]],
        },
    }
    land_bytes = json.dumps(land_document, separators=(",", ":")).encode()
    return ResolvedCandidateSnapshot(
        UUID(plan["projectId"]), UUID(plan["planId"]), uuid4(),
        UUID(plan["landRevisionId"]), UUID(plan["requirementsRevisionId"]),
        geometry_json, compute_geometry_hash(geometry_json),
        "synthetic-frame-v1",
        ResolvedConfirmedLand(
            UUID(plan["projectId"]), UUID(plan["landRevisionId"]), "synthetic-frame-v1",
            "sha256:" + sha256(land_bytes).hexdigest(), land_bytes, True,
        ),
        TrustedValidationDependencies(True, "REVIEWED", "synthetic-rules-v1"),
        (MetricGeometryInput("synthetic-frame-v1", box(0, 0, 8, 3)),),
        (MetricGeometryInput("synthetic-frame-v1", box(-0.1, -0.1, 8.1, 3.1)),),
    )


def _request(snapshot: ResolvedCandidateSnapshot, **changes):
    body = {
        "projectId": str(snapshot.project_id),
        "planId": str(snapshot.plan_id),
        "candidateId": str(snapshot.candidate_id),
        "geometryHash": snapshot.geometry_hash,
    }
    body.update(changes)
    return body


def _client(resolver) -> TestClient:
    return TestClient(
        create_validation_app(resolver, InternalAuth.from_tokens([TOKEN])),
        headers={AUTH_HEADER: TOKEN},
    )


def test_server_resolved_snapshot_returns_bound_evidence() -> None:
    snapshot = _snapshot()

    async def resolver(project_id, plan_id, candidate_id):
        assert (project_id, plan_id, candidate_id) == (
            snapshot.project_id, snapshot.plan_id, snapshot.candidate_id
        )
        return snapshot

    response = _client(resolver).post("/plans/validate", json=_request(snapshot))
    assert response.status_code == 200
    body = response.json()
    assert body["projectId"] == str(snapshot.project_id)
    assert body["planId"] == str(snapshot.plan_id)
    assert body["candidateId"] == str(snapshot.candidate_id)
    assert body["geometryHash"] == snapshot.geometry_hash
    assert body["geometryValid"] is True


def test_authentication_is_required_and_repeated_header_is_rejected() -> None:
    snapshot = _snapshot()

    async def resolver(*_):
        return snapshot

    app = create_validation_app(resolver, InternalAuth.from_tokens([TOKEN]))
    assert TestClient(app).post("/plans/validate", json=_request(snapshot)).status_code == 401
    response = TestClient(app).post(
        "/plans/validate", json=_request(snapshot),
        headers=[(AUTH_HEADER, TOKEN), (AUTH_HEADER, TOKEN)],
    )
    assert response.status_code == 401
    assert response.json() == {"code": "UNAUTHENTICATED"}


def test_missing_resolver_fails_closed() -> None:
    snapshot = _snapshot()
    response = _client(None).post("/plans/validate", json=_request(snapshot))
    assert response.status_code == 503
    assert response.json() == {"code": "VALIDATION_DEPENDENCY_UNAVAILABLE"}


def test_dependency_failure_is_sanitized() -> None:
    snapshot = _snapshot()

    async def resolver(*_):
        raise SnapshotUnavailable("private database details")

    response = _client(resolver).post("/plans/validate", json=_request(snapshot))
    assert response.status_code == 503
    assert response.json() == {"code": "VALIDATION_DEPENDENCY_UNAVAILABLE"}
    assert "private" not in response.text


def test_missing_confirmed_land_is_a_dependency_failure() -> None:
    snapshot = _snapshot()
    missing = ResolvedCandidateSnapshot(**{**snapshot.__dict__, "confirmed_land": None})

    async def resolver(*_):
        return missing

    response = _client(resolver).post("/plans/validate", json=_request(snapshot))
    assert response.status_code == 503
    assert response.json() == {"code": "CONFIRMED_LAND_UNAVAILABLE"}


def test_mismatched_confirmed_land_binding_is_rejected() -> None:
    snapshot = _snapshot()
    mismatched_land = ResolvedConfirmedLand(
        snapshot.project_id, uuid4(), snapshot.coordinate_frame_id,
        snapshot.confirmed_land.geometry_hash, snapshot.confirmed_land.geometry_bytes, True,
    )
    mismatched = ResolvedCandidateSnapshot(
        **{**snapshot.__dict__, "confirmed_land": mismatched_land}
    )

    async def resolver(*_):
        return mismatched

    response = _client(resolver).post("/plans/validate", json=_request(snapshot))
    assert response.status_code == 503
    assert response.json() == {"code": "INVALID_DEPENDENCY_RESPONSE"}


def test_stale_hash_is_rejected_before_evidence() -> None:
    snapshot = _snapshot()

    async def resolver(*_):
        return snapshot

    response = _client(resolver).post(
        "/plans/validate", json=_request(snapshot, geometryHash="sha256:" + "0" * 64)
    )
    assert response.status_code == 409
    assert response.json() == {"code": "CANDIDATE_SNAPSHOT_STALE"}


def test_malformed_and_oversized_requests_are_bounded() -> None:
    snapshot = _snapshot()

    async def resolver(*_):
        return snapshot

    client = _client(resolver)
    malformed = client.post("/plans/validate", content=b"{", headers={"content-type": "application/json"})
    assert malformed.status_code == 422
    assert malformed.json() == {"code": "VALIDATION_FAILED"}
    oversized = client.post(
        "/plans/validate", content=b"x" * 20_000, headers={"content-type": "application/json"}
    )
    assert oversized.status_code == 413
    assert oversized.json() == {"code": "PAYLOAD_TOO_LARGE"}


def test_duplicate_properties_and_wrong_media_type_are_rejected() -> None:
    snapshot = _snapshot()

    async def resolver(*_):
        return snapshot

    client = _client(resolver)
    duplicate = json.dumps(_request(snapshot))[:-1] + ',"projectId":"' + str(snapshot.project_id) + '"}'
    response = client.post(
        "/plans/validate", content=duplicate, headers={"content-type": "application/json"}
    )
    assert response.status_code == 422
    assert response.json() == {"code": "VALIDATION_FAILED"}
    wrong_type = client.post(
        "/plans/validate", content=json.dumps(_request(snapshot)), headers={"content-type": "text/plain"}
    )
    assert wrong_type.status_code == 415
    assert wrong_type.json() == {"code": "JSON_REQUIRED"}


def test_resolver_timeout_is_sanitized() -> None:
    snapshot = _snapshot()

    async def resolver(*_):
        await asyncio.sleep(0.1)
        return snapshot

    client = TestClient(
        create_validation_app(
            resolver, InternalAuth.from_tokens([TOKEN]), resolver_timeout_seconds=0.01
        ),
        headers={AUTH_HEADER: TOKEN},
    )
    response = client.post("/plans/validate", json=_request(snapshot))
    assert response.status_code == 504
    assert response.json() == {"code": "VALIDATION_DEPENDENCY_TIMEOUT"}


def test_truthy_non_boolean_confirmation_is_unavailable() -> None:
    snapshot = _snapshot()
    land = ResolvedConfirmedLand(**{**snapshot.confirmed_land.__dict__, "confirmed": 1})
    malformed = ResolvedCandidateSnapshot(**{**snapshot.__dict__, "confirmed_land": land})

    async def resolver(*_):
        return malformed

    response = _client(resolver).post("/plans/validate", json=_request(snapshot))
    assert response.status_code == 503
    assert response.json() == {"code": "CONFIRMED_LAND_UNAVAILABLE"}


def test_malformed_resolver_response_is_sanitized() -> None:
    snapshot = _snapshot()

    async def resolver(*_):
        return object()

    response = _client(resolver).post("/plans/validate", json=_request(snapshot))
    assert response.status_code == 503
    assert response.json() == {"code": "INVALID_DEPENDENCY_RESPONSE"}


def test_malformed_nested_land_response_is_sanitized() -> None:
    snapshot = _snapshot()
    malformed = ResolvedCandidateSnapshot(**{**snapshot.__dict__, "confirmed_land": object()})

    async def resolver(*_):
        return malformed

    response = _client(resolver).post("/plans/validate", json=_request(snapshot))
    assert response.status_code == 503
    assert response.json() == {"code": "INVALID_DEPENDENCY_RESPONSE"}
