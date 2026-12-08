"""WP02: regulatory document administration — validation, pages, duplicates, lifecycle, security."""
import io
import json

import pytest
from fastapi.testclient import TestClient
from pypdf import PdfWriter

from app.internal.auth import AUTH_HEADER, InternalAuth
from app.main import create_app
from app.regulations.v3.documents import (
    DocumentError,
    DocumentMetadataV3,
    page_text,
    read_pdf,
    register_document,
    safe_stored_name,
    transition,
)
from tests.v3.test_generation_v3 import TOKEN


def pdf(pages: int = 2) -> bytes:
    writer = PdfWriter()
    for _ in range(pages):
        writer.add_blank_page(width=200, height=200)
    buf = io.BytesIO()
    writer.write(buf)
    return buf.getvalue()


def meta(**over) -> DocumentMetadataV3:
    return DocumentMetadataV3.model_validate({
        "schemaVersion": "bm-regulation-document/1",
        "title": "Synthetic Test Regulation",
        "issuingAuthority": "Synthetic test authority (not real)",
        "jurisdictionId": "SYNTH-AUTHORITY-1",
        "category": "REGULATION",
        "documentVersion": "2026.1",
        "synthetic": True,
        **over,
    })


def test_a_registered_document_records_its_checksum_pages_and_metadata():
    record = register_document(pdf(3), meta())
    assert record["documentId"] == record["checksum"] and len(record["checksum"]) == 64
    assert record["pageCount"] == 3 and len(record["pages"]) == 3
    assert record["state"] == "DRAFT" and record["synthetic"] is True
    assert record["title"] == "Synthetic Test Regulation" and record["category"] == "REGULATION"
    assert record["extractionFailures"] == []


def test_only_a_real_pdf_is_accepted_and_the_reason_is_explicit():
    for content, code in [(b"", "DOCUMENT_EMPTY"), (b"not a pdf at all", "DOCUMENT_NOT_PDF"),
                          (b"%PDF-1.7 truncated", "DOCUMENT_UNREADABLE")]:
        with pytest.raises(DocumentError) as error:
            read_pdf(content)
        assert str(error.value) == code


def test_an_oversized_document_is_refused_before_it_is_parsed():
    with pytest.raises(DocumentError) as error:
        read_pdf(b"%PDF-" + b"0" * (64 * 1024 * 1024 + 1))
    assert str(error.value) == "DOCUMENT_TOO_LARGE"


def test_a_scanned_document_without_text_is_flagged_for_ocr_not_silently_accepted():
    record = register_document(pdf(2), meta())
    assert record["needsOcr"] is True and record["pagesWithoutText"] == [1, 2]


def test_the_stored_name_cannot_escape_its_folder_or_collide():
    name = safe_stored_name("../../etc/passwd\u0000 Act", "a" * 64)
    assert "/" not in name and ".." not in name and "\u0000" not in name
    assert name.endswith(".pdf") and "aaaaaaaaaaaaaaaa" in name


def test_the_same_bytes_or_the_same_version_are_refused_as_duplicates():
    content = pdf(1)
    first = register_document(content, meta())
    with pytest.raises(DocumentError) as same:
        register_document(content, meta(title="A different title"), existing=[first])
    assert str(same.value) == "DOCUMENT_ALREADY_REGISTERED"
    with pytest.raises(DocumentError) as clash:
        register_document(pdf(2), meta(), existing=[first])
    assert str(clash.value) == "DOCUMENT_VERSION_CONFLICT"
    # a genuinely new version of the same document is allowed
    assert register_document(pdf(2), meta(documentVersion="2026.2"), existing=[first])["pageCount"] == 2


def test_metadata_refuses_values_it_cannot_trust():
    with pytest.raises(ValueError):
        meta(sourceUrl="javascript:alert(1)")
    with pytest.raises(ValueError):
        meta(effectiveFrom="2026-05-01", effectiveTo="2026-01-01")
    assert meta(sourceUrl="https://example.invalid/gazette.pdf").sourceUrl.startswith("https://")


def test_the_lifecycle_only_allows_declared_moves():
    transition("DRAFT", "PENDING_REVIEW", actor="a1")
    transition("PENDING_REVIEW", "REVIEWED", actor="a2", previous_actor="a1")
    with pytest.raises(DocumentError) as skipped:
        transition("DRAFT", "PUBLISHED", actor="a1")
    assert str(skipped.value) == "DOCUMENT_TRANSITION_NOT_ALLOWED"
    with pytest.raises(DocumentError) as unknown:
        transition("DRAFT", "SOMETHING", actor="a1")
    assert str(unknown.value) == "DOCUMENT_STATE_UNKNOWN"


def test_publication_needs_a_second_administrator_and_respects_the_hold():
    with pytest.raises(DocumentError) as alone:
        transition("APPROVED", "PUBLISHED", actor="a1", previous_actor="a1", synthetic=True)
    assert str(alone.value) == "SECOND_ADMINISTRATOR_REQUIRED"
    transition("APPROVED", "PUBLISHED", actor="a2", previous_actor="a1", synthetic=True)
    with pytest.raises(DocumentError) as hold:
        transition("APPROVED", "PUBLISHED", actor="a2", previous_actor="a1", synthetic=False)
    assert str(hold.value) == "REAL_DOCUMENT_ACTIVATION_ON_HOLD"


def test_page_text_is_addressable_for_a_reviewer():
    record = register_document(pdf(2), meta())
    assert page_text(record, 2)["page"] == 2
    with pytest.raises(DocumentError) as missing:
        page_text(record, 9)
    assert str(missing.value) == "DOCUMENT_PAGE_NOT_FOUND"


def test_inspect_route_is_authenticated_and_reports_failures_as_codes():
    client = TestClient(create_app(InternalAuth.from_tokens([TOKEN])), raise_server_exceptions=False)
    declared = json.dumps(json.loads(meta().model_dump_json()))
    headers = {AUTH_HEADER: TOKEN, "content-type": "application/pdf", "x-buildmind-document": declared}
    assert client.post("/internal/v3/regulations/documents/inspect", content=pdf(1),
                       headers={k: v for k, v in headers.items() if k != AUTH_HEADER}).status_code == 401
    res = client.post("/internal/v3/regulations/documents/inspect", content=pdf(1), headers=headers)
    assert res.status_code == 200 and res.json()["pageCount"] == 1
    bad = client.post("/internal/v3/regulations/documents/inspect", content=b"nope", headers=headers)
    assert bad.status_code == 422
    no_meta = client.post("/internal/v3/regulations/documents/inspect", content=pdf(1),
                          headers={AUTH_HEADER: TOKEN, "content-type": "application/pdf"})
    assert no_meta.status_code == 422
