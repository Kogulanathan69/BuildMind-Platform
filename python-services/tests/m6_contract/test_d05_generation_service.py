"""Focused D05 tests for real Python generation service and POST /plans/generate route."""

import json
from copy import deepcopy
from datetime import datetime, timezone
from hashlib import sha256
from pathlib import Path
from uuid import UUID

import pytest
from fastapi.testclient import TestClient

from app.geometry import layout_validation as d04
from app.internal.auth import InternalAuth
from app.main import create_app
from app.plans.generation import service as d05_service
from app.plans.generation.contracts import GenerationInput, GenerationResult
from app.plans.generation.routes import AUTH_HEADER, TOKENS_ENV_VAR
from app.plans.generation.service import generate_plans
from app.validation.boundary import parse_contract_json
from app.validation.geometry_checks import validate_plan_geometry

# Test D05 router authentication independently.
# Captain global authentication is verified separately.
app = create_app(auth=InternalAuth((), required=False))

FIXTURE = Path(__file__).parent / "fixtures" / "generation-input.v0.1-draft.json"
REVIEWER = "20000000-0000-4000-8000-000000000001"
SECOND_SLOT = "10000000-0000-4000-8000-000000000005"
TEST_INTERNAL_TOKEN = "m6-d05-internal-test-token-for-ci-2026"


@pytest.fixture(autouse=True)
def _configure_internal_auth(monkeypatch):
    monkeypatch.setenv(TOKENS_ENV_VAR, TEST_INTERNAL_TOKEN)


def _authorized_client():
    return TestClient(app, headers={AUTH_HEADER: TEST_INTERNAL_TOKEN})


def _reviewed_evidence(distances=(0, 0, 0, 0), rule_set="synthetic-rules-v1"):
    return {
        "status": "REVIEWED",
        "ruleSetVersion": rule_set,
        "constraints": [
            {
                "ruleId": f"SYN-SETBACK-{i}",
                "type": "setback",
                "source": {
                    "sourceVersion": "synthetic-source-v1",
                    "sourceLocator": f"synthetic:edge-{i}",
                    "jurisdiction": "synthetic-jurisdiction",
                },
                "parcelEdgeIndex": i,
                "distanceM": d,
                "applicability": {"status": "APPLICABLE", "basis": "synthetic review"},
                "reviewedBy": REVIEWER,
                "reviewReference": "synthetic-review-1",
            }
            for i, d in enumerate(distances)
        ],
        "gaps": [],
    }


def _valid_payload(
    *,
    width=10.0,
    height=8.0,
    distances=(0, 0, 0, 0),
    rooms=None,
    adjacency=None,
    seed=42,
):
    data = json.loads(FIXTURE.read_text(encoding="utf-8"))
    data["land"]["boundary"]["exterior"] = [
        {"x": 0, "y": 0},
        {"x": width, "y": 0},
        {"x": width, "y": height},
        {"x": 0, "y": height},
        {"x": 0, "y": 0},
    ]
    data["regulatoryEvidence"] = _reviewed_evidence(distances)
    data["seed"] = seed
    if rooms is not None:
        data["roomProgram"]["rooms"] = rooms
    else:
        data["roomProgram"]["rooms"] = [
            {
                "slotId": data["roomProgram"]["rooms"][0]["slotId"],
                "roomType": "bedroom",
                "dimensions": {"minWidthM": 2, "minDepthM": 2},
            },
            {
                "slotId": SECOND_SLOT,
                "roomType": "kitchen",
                "dimensions": {"minWidthM": 2, "minDepthM": 2},
            },
        ]
    if adjacency is not None:
        data["adjacencyPreferences"] = adjacency
    else:
        data["adjacencyPreferences"] = [
            {
                "fromSlotId": data["roomProgram"]["rooms"][0]["slotId"],
                "toSlotId": SECOND_SLOT,
                "relationship": "adjacent",
            }
        ]
    return data


def test_successful_generation_produces_three_distinct_validated_alternatives():
    payload = _valid_payload()
    request = parse_contract_json(GenerationInput, json.dumps(payload))
    fixed_now = datetime(2026, 11, 26, 12, 0, 0, 123456, tzinfo=timezone.utc)

    result = generate_plans(request, clock=lambda: fixed_now)

    assert result.outcome == "SUCCESS"
    assert result.reasonCode is None
    assert len(result.alternatives) == 3
    assert result.projectId == request.projectId
    assert result.landRevisionId == request.landRevisionId
    assert result.requirementsRevisionId == request.requirementsRevisionId
    assert result.seed == 42

    # Re-parse through strict wire boundary
    wire = result.model_dump_json()
    reparsed = parse_contract_json(GenerationResult, wire)
    assert reparsed == result

    alt_ids = {alt.alternativeId for alt in result.alternatives}
    plan_ids = {alt.geometry.planId for alt in result.alternatives}
    sig_values = {alt.diversitySignature.value for alt in result.alternatives}
    assert len(alt_ids) == 3
    assert len(plan_ids) == 3
    assert len(sig_values) == 3

    expected_revisions = (request.projectId, request.landRevisionId, request.requirementsRevisionId)
    for alt in result.alternatives:
        assert alt.revision_key() == expected_revisions
        assert alt.validation.geometryValid is True
        assert alt.validation.requirementsMatch is True
        assert alt.validation.hasBlockingIssues is False
        assert alt.validation.regulatoryEvidenceStatus == "REVIEWED"
        assert alt.validation.ruleSetVersion == "synthetic-rules-v1"
        assert alt.metrics.roomCount == 2
        assert alt.metrics.floorAreaM2 == pytest.approx(8.0)
        assert alt.metrics.footprintAreaM2 == pytest.approx(8.0)
        expected_hash = sha256(alt.geometry.model_dump_json().encode("utf-8")).hexdigest()
        assert alt.validation.geometryHash == expected_hash
        # M3 geometry topology and shared-wall coverage checks must pass cleanly
        assert validate_plan_geometry(alt.geometry) == []
        # Shared wall between the 2 adjacent rooms should deduplicate into <= 7 walls (not 8)
        assert len(alt.geometry.floors[0].walls) < 8


def test_deterministic_output_across_repeated_calls():
    request = parse_contract_json(GenerationInput, json.dumps(_valid_payload()))
    fixed_now = datetime(2026, 11, 26, 12, 0, 0, tzinfo=timezone.utc)
    first = generate_plans(request, clock=lambda: fixed_now)
    second = generate_plans(request, clock=lambda: fixed_now)
    assert first == second


def test_fewer_than_three_distinct_alternatives_fails_truthfully():
    # A 2.02m x 4.02m parcel with 2 adjacent 2x2 rooms has only 1 valid distinct cluster (< 0.05m shift)
    payload = _valid_payload(width=2.02, height=4.02)
    request = parse_contract_json(GenerationInput, json.dumps(payload))

    result = generate_plans(request)

    assert result.outcome == "FAILED"
    assert result.reasonCode == "INSUFFICIENT_DISTINCT_ALTERNATIVES"
    assert result.alternatives == []
    assert any(d.code == "INSUFFICIENT_DISTINCT_ALTERNATIVES" and d.severity == "CRITICAL" for d in result.diagnostics)


def test_buildable_area_insufficient_reports_infeasible():
    # 10x8 parcel with 4m setback on all edges leaves 2x0 empty buildable region
    payload = _valid_payload(distances=(4, 4, 4, 4))
    request = parse_contract_json(GenerationInput, json.dumps(payload))

    result = generate_plans(request)

    assert result.outcome == "INFEASIBLE"
    assert result.reasonCode == "BUILDABLE_AREA_INSUFFICIENT"
    assert result.alternatives == []


def test_invalid_land_geometry_reports_polygon_invalid():
    payload = _valid_payload()
    # Self-intersecting bowtie polygon
    payload["land"]["boundary"]["exterior"] = [
        {"x": 0, "y": 0},
        {"x": 10, "y": 8},
        {"x": 10, "y": 0},
        {"x": 0, "y": 8},
        {"x": 0, "y": 0},
    ]
    request = parse_contract_json(GenerationInput, json.dumps(payload))

    result = generate_plans(request)

    assert result.outcome == "FAILED"
    assert result.reasonCode == "POLYGON_INVALID"
    assert result.alternatives == []


def test_missing_or_conflicting_evidence_reports_needs_review():
    payload = json.loads(FIXTURE.read_text(encoding="utf-8"))
    request = parse_contract_json(GenerationInput, json.dumps(payload))
    missing_result = generate_plans(request)
    assert missing_result.outcome == "NEEDS_REVIEW"
    assert missing_result.reasonCode == "SETBACK_EVIDENCE_MISSING"
    assert missing_result.alternatives == []

    conflict_payload = _valid_payload()
    conflict_payload["regulatoryEvidence"]["status"] = "CONFLICTING"
    conflict_payload["regulatoryEvidence"]["gaps"] = [{"code": "CONFLICTING_SOURCES"}]
    conflict_request = parse_contract_json(GenerationInput, json.dumps(conflict_payload))
    conflict_result = generate_plans(conflict_request)
    assert conflict_result.outcome == "NEEDS_REVIEW"
    assert conflict_result.reasonCode == "REGULATORY_EVIDENCE_CONFLICT"


def test_search_exhausted_when_rooms_cannot_fit_shape():
    # 10 x 2 parcel has area 20m2 >= 16m2 required, but a 3x3 room cannot fit in height 2m
    payload = _valid_payload(
        width=10.0,
        height=2.0,
        rooms=[
            {
                "slotId": str(UUID(int=1)),
                "roomType": "bedroom",
                "dimensions": {"minWidthM": 3, "minDepthM": 3},
            }
        ],
        adjacency=[],
    )
    request = parse_contract_json(GenerationInput, json.dumps(payload))
    result = generate_plans(request)
    assert result.outcome == "FAILED"
    assert result.reasonCode == "SEARCH_EXHAUSTED"
    assert result.alternatives == []


def test_dependency_unavailable_maps_to_unavailable(monkeypatch):
    request = parse_contract_json(GenerationInput, json.dumps(_valid_payload()))

    def fake_generate(*args, **kwargs):
        return d04.Generation(d04.Status.DEPENDENCY_UNAVAILABLE, "GEOMETRY_DEPENDENCY_UNAVAILABLE")

    monkeypatch.setattr(d05_service.d04, "generate_alternatives", fake_generate)
    result = generate_plans(request)
    assert result.outcome == "UNAVAILABLE"
    assert result.reasonCode == "GENERATION_UNAVAILABLE"
    assert result.alternatives == []


def test_http_generate_endpoint_succeeds_and_validates_strictly():
    client = _authorized_client()
    payload = _valid_payload()

    response = client.post("/plans/generate", json=payload)

    assert response.status_code == 200
    parsed = parse_contract_json(GenerationResult, response.text)
    assert parsed.outcome == "SUCCESS"
    assert len(parsed.alternatives) == 3


def test_http_generate_rejects_malformed_duplicate_nonjson_and_oversized():
    client = _authorized_client()

    non_json = client.post("/plans/generate", content=b"{}", headers={"Content-Type": "text/plain"})
    assert non_json.status_code == 415
    assert non_json.json()["code"] == "JSON_REQUIRED"

    bad_payload = client.post(
        "/plans/generate",
        content=b'{"schemaVersion":"m6-generation-input/0.1-draft","unexpectedSecret":"sensitive-lot-42"}',
        headers={"Content-Type": "application/json"},
    )
    assert bad_payload.status_code == 422
    assert bad_payload.json()["code"] == "VALIDATION_FAILED"
    assert "sensitive-lot-42" not in bad_payload.text

    dup = client.post(
        "/plans/generate",
        content=b'{"seed":1,"seed":2}',
        headers={"Content-Type": "application/json"},
    )
    assert dup.status_code == 422
    assert dup.json()["code"] == "VALIDATION_FAILED"

    too_big = client.post(
        "/plans/generate",
        content=b"{" + b" " * 1_048_600 + b"}",
        headers={"Content-Type": "application/json"},
    )
    assert too_big.status_code == 413
    assert too_big.json()["code"] == "PAYLOAD_TOO_LARGE"


def test_http_generate_fails_closed_when_token_is_unconfigured(monkeypatch):
    monkeypatch.delenv(TOKENS_ENV_VAR, raising=False)
    response = TestClient(app).post(
        "/plans/generate", json=_valid_payload(), headers={AUTH_HEADER: TEST_INTERNAL_TOKEN}
    )
    assert response.status_code == 503
    assert response.json() == {"code": "AUTH_NOT_CONFIGURED"}


def test_http_generate_enforces_internal_token_when_configured(monkeypatch):
    client = TestClient(app)
    payload = _valid_payload()
    token = "a" * 32
    monkeypatch.setenv(TOKENS_ENV_VAR, token)

    missing = client.post("/plans/generate", json=payload)
    assert missing.status_code == 401
    assert missing.json()["code"] == "UNAUTHENTICATED"

    wrong = client.post("/plans/generate", json=payload, headers={AUTH_HEADER: "wrong"})
    assert wrong.status_code == 401

    ok = client.post("/plans/generate", json=payload, headers={AUTH_HEADER: token})
    assert ok.status_code == 200
    assert ok.json()["outcome"] == "SUCCESS"


def test_http_generate_sanitizes_internal_exception(monkeypatch):
    client = _authorized_client()
    payload = _valid_payload()

    def boom(_request):
        raise RuntimeError("secret-internal-host:8000")

    monkeypatch.setattr("app.plans.generation.routes.generate_plans", boom)
    response = client.post("/plans/generate", json=payload)
    assert response.status_code == 500
    assert response.json() == {"code": "INTERNAL_ERROR"}
    assert "secret-internal-host" not in response.text


def test_http_generate_uses_captain_canonical_credentials(monkeypatch):
    """Production-style app + one canonical token; no D05-specific secret needed."""
    monkeypatch.setenv(TOKENS_ENV_VAR, TEST_INTERNAL_TOKEN)
    from app.internal.auth import InternalAuth
    protected_app = create_app(auth=InternalAuth.from_environment())
    c = TestClient(protected_app)
    assert c.post("/plans/generate", json=_valid_payload()).status_code == 401
    response = c.post("/plans/generate", json=_valid_payload(), headers={AUTH_HEADER: TEST_INTERNAL_TOKEN})
    assert response.status_code == 200
    assert response.json()["outcome"] == "SUCCESS"
    assert c.post("/internal/v1/generation/run", json={}, headers={AUTH_HEADER: TEST_INTERNAL_TOKEN}).status_code == 422


def test_http_generate_honors_captain_token_file(monkeypatch, tmp_path):
    """Container-secret-file configuration works without a second token variable."""
    secret = tmp_path / "python-token"
    secret.write_text(TEST_INTERNAL_TOKEN + "\n", encoding="ascii")
    monkeypatch.delenv(TOKENS_ENV_VAR, raising=False)
    monkeypatch.setenv(TOKENS_ENV_VAR + "_FILE", str(secret))
    protected_app = create_app(auth=InternalAuth.from_environment())
    response = TestClient(protected_app).post(
        "/plans/generate", json=_valid_payload(), headers={AUTH_HEADER: TEST_INTERNAL_TOKEN}
    )
    assert response.status_code == 200


def test_legacy_d05_secret_does_not_override_canonical_auth(monkeypatch):
    """The removed D05-only setting must never unlock the protected route."""
    monkeypatch.delenv(TOKENS_ENV_VAR, raising=False)
    monkeypatch.setenv("BUILDMIND_PYTHON_INTERNAL_TOKENS", TEST_INTERNAL_TOKEN)
    response = TestClient(app).post(
        "/plans/generate", json=_valid_payload(), headers={AUTH_HEADER: TEST_INTERNAL_TOKEN}
    )
    assert response.status_code == 503
    assert response.json() == {"code": "AUTH_NOT_CONFIGURED"}
