"""Rendering one page of a stored survey for the viewer (zoom, rotate, highlight). SYNTHETIC documents only."""
import base64
import hashlib
import shutil

import pytest

from app.internal.survey_page import IntegrityRejected, SurveyPageRequest, render
from tests.survey_fixtures import Sheet

pytestmark = pytest.mark.skipif(shutil.which("pdftoppm") is None, reason="Poppler is required")


def request(content: bytes, page: int = 1, **over) -> SurveyPageRequest:
    return SurveyPageRequest.model_validate({
        "schemaVersion": "captain-survey-page/1", "mediaType": "application/pdf", "pageNumber": page,
        "byteLength": len(content), "sha256": hashlib.sha256(content).hexdigest(),
        "contentBase64": base64.b64encode(content).decode(), **over})


def two_pages() -> bytes:
    return Sheet().text(60, 60, "Page one", 14).build(Sheet().text(60, 60, "Page two", 14))


def test_a_page_is_rendered_as_a_bounded_png_with_the_page_count():
    answer = render(request(two_pages(), 2))
    png = base64.b64decode(answer["contentBase64"])
    assert png.startswith(b"\x89PNG\r\n\x1a\n") and len(png) < 2_500_000
    assert (answer["pageNumber"], answer["pageCount"], answer["mediaType"]) == (2, 2, "image/png")
    assert 0 < answer["width"] <= 1800 and 0 < answer["height"] <= 1800


def test_a_page_that_does_not_exist_is_refused():
    with pytest.raises(IntegrityRejected, match="PAGE_NOT_FOUND"):
        render(request(two_pages(), 3))


def test_a_changed_or_malformed_document_is_refused_without_rendering():
    good = two_pages()
    with pytest.raises(IntegrityRejected, match="CONTENT_INTEGRITY_MISMATCH"):
        render(request(good, sha256="0" * 64))
    broken = b"%PDF-1.4 not really a document"
    with pytest.raises(IntegrityRejected, match="DOCUMENT_UNREADABLE"):
        render(request(broken))


def test_only_pdf_pages_are_rendered_here():
    with pytest.raises(ValueError):
        request(two_pages(), mediaType="image/png")
