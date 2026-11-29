import hashlib
import json

import pytest

from regulation_extraction.document_loader import load_synthetic_document, load_verified_documents


def test_load_synthetic_document_preserves_pages_and_hashes():
    doc = load_synthetic_document(
        document_id="a" * 64,
        document_name="synthetic/test.pdf",
        pages=["Page 1\n1. Rear space minimum 3 m."],
        jurisdiction="Synthetic Test Council",
    )
    assert doc.synthetic is True
    assert doc.page_text(1) == "Page 1\n1. Rear space minimum 3 m."
    assert doc.pages[0].printed_page == "1"
    assert doc.page_text(2) is None


def test_load_verified_documents_enforces_pdf_sha256(tmp_path):
    pdf_bytes = b"%PDF-1.4\nsynthetic test bytes\n"
    doc_id = hashlib.sha256(pdf_bytes).hexdigest()
    pdf_file = tmp_path / "input_pdfs" / "sample.pdf"
    pdf_file.parent.mkdir(parents=True)
    pdf_file.write_bytes(pdf_bytes)

    rec_file = tmp_path / "records" / "sample.json"
    rec_file.parent.mkdir(parents=True)
    rec_file.write_text(
        json.dumps(
            {
                "document_id": doc_id,
                "source": "sample.pdf",
                "page_count": 1,
                "pages": [{"page_number": 1, "text": "1. Front setback shall be at least 3 m.", "extraction_error": None}],
            }
        ),
        encoding="utf-8",
    )
    meta_file = tmp_path / "records" / "meta.json"
    meta_file.write_text(json.dumps({"document_id": doc_id, "source": "sample.pdf", "jurisdiction": "Synthetic Metro"}), encoding="utf-8")

    manifest = tmp_path / "manifest.json"
    manifest.write_text(
        json.dumps(
            {
                "schema_version": 1,
                "documents": [
                    {
                        "document_id": doc_id,
                        "source_pdf": "sample.pdf",
                        "record": "records/sample.json",
                        "metadata": "records/meta.json",
                    }
                ],
            }
        ),
        encoding="utf-8",
    )

    loaded = load_verified_documents(tmp_path, "manifest.json")
    assert len(loaded) == 1
    assert loaded[0].synthetic is False
    assert loaded[0].document_sha256 == doc_id

    # Tampering PDF bytes causes SHA-256 rejection.
    pdf_file.write_bytes(b"%PDF-1.4\ntampered\n")
    with pytest.raises(ValueError, match="hash"):
        load_verified_documents(tmp_path, "manifest.json")
