"""Verified regulation document loader reusing rag-service corpus & SHA-256 identity guards."""

from __future__ import annotations

import hashlib
import json
from dataclasses import dataclass, field
from pathlib import Path
from typing import Any

from regulation_retrieval.corpus import inside, load_corpus, sha256, validate_record
from regulation_retrieval.corpus_step4 import load_step4_corpus


@dataclass(frozen=True)
class VerifiedPage:
    page_number: int
    text: str
    extraction_error: str | None = None
    printed_page: str | None = None


@dataclass(frozen=True)
class VerifiedDocument:
    document_id: str
    document_name: str
    document_sha256: str
    record_sha256: str
    pages: tuple[VerifiedPage, ...]
    jurisdiction: str | None = None
    jurisdiction_verification_status: str = "unresolved"
    authority: str | None = None
    district: str | None = None
    zone: str | None = None
    council_name_ambiguity: bool = False
    applicability: str | None = None
    synthetic: bool = False
    warnings: tuple[str, ...] = field(default_factory=tuple)

    def page_text(self, page_number: int) -> str | None:
        if 1 <= page_number <= len(self.pages):
            return self.pages[page_number - 1].text
        return None


def _hash_text_payload(payload: Any) -> str:
    encoded = json.dumps(payload, sort_keys=True, ensure_ascii=False, separators=(",", ":")).encode("utf-8")
    return hashlib.sha256(encoded).hexdigest()


def _detect_printed_page(text: str) -> str | None:
    for line in text.splitlines()[:4]:
        stripped = line.strip()
        if stripped.lower().startswith("page ") and len(stripped) <= 24:
            return stripped[5:].strip()
    return None


def from_loaded_corpus_entry(entry: dict[str, Any], *, synthetic: bool = False) -> VerifiedDocument:
    """Convert an entry from regulation_retrieval.corpus or corpus_step4 into VerifiedDocument."""
    record = entry["record"]
    meta = entry.get("metadata") or {}
    step4 = meta.get("step4_source") or {}
    did = record["document_id"]
    pdf_path = entry.get("pdf_path")
    if pdf_path and Path(pdf_path).is_file():
        doc_sha = sha256(pdf_path)
        if doc_sha != did:
            raise ValueError(f"PDF SHA-256 mismatch for {did}")
    else:
        doc_sha = did

    pages = tuple(
        VerifiedPage(
            page_number=p["page_number"],
            text=p["text"],
            extraction_error=p.get("extraction_error"),
            printed_page=_detect_printed_page(p["text"]),
        )
        for p in record["pages"]
    )
    return VerifiedDocument(
        document_id=did,
        document_name=record["source"],
        document_sha256=doc_sha,
        record_sha256=entry.get("record_sha256") or _hash_text_payload(record),
        pages=pages,
        jurisdiction=meta.get("jurisdiction") or step4.get("jurisdiction"),
        jurisdiction_verification_status=step4.get("jurisdiction_verification_status")
        or ("document_supported" if meta.get("jurisdiction") else "unresolved"),
        authority=meta.get("authority") or step4.get("authority"),
        district=meta.get("district"),
        zone=meta.get("zone"),
        council_name_ambiguity=bool(step4.get("council_name_ambiguity", False)),
        applicability=step4.get("applicability"),
        synthetic=synthetic,
        warnings=tuple(meta.get("warnings") or ()),
    )


def load_verified_documents(
    corpus_root: str | Path,
    manifest_rel_or_path: str | Path,
    *,
    step4: bool = False,
) -> list[VerifiedDocument]:
    """Load and hash-verify an official corpus via the existing corpus loaders (never bypasses identity checks)."""
    root = Path(corpus_root).resolve()
    manifest_p = Path(manifest_rel_or_path)
    if not manifest_p.is_absolute():
        manifest_p = inside(root, manifest_rel_or_path)
    entries = load_step4_corpus(root, manifest_p) if step4 else load_corpus(root, manifest_p)
    return [from_loaded_corpus_entry(entry, synthetic=False) for entry in entries]


def load_synthetic_document(
    *,
    document_id: str,
    document_name: str,
    pages: list[str],
    jurisdiction: str | None = None,
    authority: str | None = None,
    district: str | None = None,
    zone: str | None = None,
    council_name_ambiguity: bool = False,
    jurisdiction_verification_status: str = "document_supported",
) -> VerifiedDocument:
    """Build a verified synthetic test document validated through validate_record."""
    approved = {"document_id": document_id, "source_pdf": document_name}
    record = {
        "document_id": document_id,
        "source": document_name,
        "page_count": len(pages),
        "pages": [
            {"page_number": idx, "text": text, "extraction_error": None}
            for idx, text in enumerate(pages, 1)
        ],
    }
    validate_record(record, approved)
    return from_loaded_corpus_entry(
        {
            "record": record,
            "record_sha256": _hash_text_payload(record),
            "metadata": {
                "jurisdiction": jurisdiction,
                "authority": authority,
                "district": district,
                "zone": zone,
                "warnings": ["Synthetic document — not an official Sri Lankan regulation."],
                "step4_source": {
                    "jurisdiction": jurisdiction,
                    "jurisdiction_verification_status": jurisdiction_verification_status if jurisdiction else "unresolved",
                    "council_name_ambiguity": council_name_ambiguity,
                    "authority": authority,
                },
            },
        },
        synthetic=True,
    )
