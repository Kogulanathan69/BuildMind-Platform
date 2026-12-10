import json

from fastapi.testclient import TestClient

from app.auth import AUTH_HEADER, InternalAuth
from app.main import create_app
from regulation_extraction import cli
from regulation_extraction.document_loader import load_synthetic_document
from regulation_extraction.extraction_pipeline import extract_document_rules
from support import TEST_TOKEN
from synthetic_corpus import NORTH, NORTH_JURISDICTION, PAGES, SOUTH, SOUTH_JURISDICTION, SyntheticEngine, TITLES


def test_full_pipeline_on_repo_synthetic_corpus_and_cli(tmp_path):
    north_doc = load_synthetic_document(
        document_id=NORTH,
        document_name=TITLES[NORTH],
        pages=PAGES[NORTH],
        jurisdiction=NORTH_JURISDICTION,
        authority="Synthetic North Council",
    )
    north_job = extract_document_rules(north_doc)
    assert north_job.publishedCount == 0
    assert north_job.legalStatusVerified is False
    assert north_job.quarantinedCount == 0
    assert {c.ruleType for c in north_job.candidates} == {"REAR_SETBACK", "SIDE_SETBACK", "MAX_BUILDING_HEIGHT"}

    south_doc = load_synthetic_document(
        document_id=SOUTH,
        document_name=TITLES[SOUTH],
        pages=PAGES[SOUTH],
        jurisdiction=SOUTH_JURISDICTION,
        authority="Synthetic South Council",
    )
    south_job = extract_document_rules(south_doc)
    assert {c.ruleType for c in south_job.candidates} == {"MAX_PLOT_COVERAGE", "PARKING"}

    cli_out = tmp_path / "demo.json"
    rc = cli.main(["synthetic-demo", "--out", str(cli_out)])
    assert rc == 0
    payload = json.loads(cli_out.read_text(encoding="utf-8"))
    assert len(payload["packages"]) == 2
    for pkg in payload["packages"]:
        assert pkg["legalStatusVerified"] is False
        assert pkg["active"] is False
        assert pkg["reviewSummary"]["v0UnreviewedDraftCount"] >= 2
        for draft in pkg["v0UnreviewedDrafts"]:
            assert draft["review_status"] == "UNREVIEWED"


def test_http_extraction_routes_execute_and_return_review_package():
    app = create_app(SyntheticEngine(), InternalAuth.from_tokens([TEST_TOKEN]))
    client = TestClient(app)
    headers = {AUTH_HEADER: TEST_TOKEN}

    resp = client.post("/internal/v1/regulations/extraction/jobs", json={"documentId": NORTH}, headers=headers)
    assert resp.status_code == 201
    pkg = resp.json()
    assert pkg["legalStatusVerified"] is False
    assert pkg["active"] is False
    assert pkg["reviewSummary"]["pendingReviewCount"] == 3

    fetched = client.get(f"/internal/v1/regulations/extraction/jobs/{pkg['jobId']}", headers=headers)
    assert fetched.status_code == 200
    assert fetched.json()["jobId"] == pkg["jobId"]

    docs_resp = client.get("/internal/v1/regulations/documents", headers=headers)
    assert docs_resp.status_code == 200
    docs_json = docs_resp.json()
    assert docs_json["synthetic"] is True
    doc_ids = {d["documentId"] for d in docs_json["documents"]}
    assert NORTH in doc_ids and SOUTH in doc_ids

    app_unloaded = create_app(None, InternalAuth.from_tokens([TEST_TOKEN]))
    assert TestClient(app_unloaded).get("/internal/v1/regulations/documents", headers=headers).status_code == 503
