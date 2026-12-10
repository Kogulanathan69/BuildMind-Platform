"""Regulatory document administration (WP02).

A regulatory document is the evidence a rule points at. This module is the authoritative part of managing one:
validating the upload, recording its metadata, reading its pages safely, detecting duplicates, and moving it
through review and publication. Nothing here extracts or approves a rule — an extracted candidate never becomes
an approved rule by being stored (that is ``app/regulations/v3/rules.py`` and the two-person admin workflow).

Safety rules that hold whatever a caller sends:
  * the bytes must really be a PDF (signature, not the file name or the declared media type);
  * the stored name is derived from the document, never from a client-supplied path, so no upload can escape
    its folder or overwrite another file;
  * a page that cannot be read is reported as a failure for that page; it is never silently blank;
  * no regulatory value is invented: missing metadata stays missing.
"""
from __future__ import annotations

import hashlib
import re
from datetime import date
from typing import Annotated, Literal

from pydantic import Field, StrictBool, field_validator, model_validator

from app.geometry.footprint.contracts import ContractModel

PDF_SIGNATURE = b"%PDF-"
MAX_UPLOAD_BYTES = 64 * 1024 * 1024
MAX_PAGES = 2000
SAFE_NAME = re.compile(r"[^A-Za-z0-9 ._-]+")

CATEGORIES = ("ACT", "REGULATION", "BYLAW", "GAZETTE", "CIRCULAR", "GUIDELINE", "STANDARD", "OTHER")

# Review and publication lifecycle. A document only becomes usable evidence at PUBLISHED, and only an
# explicitly synthetic document may be published while real regulation activation is on hold (STEP 8B / G06).
STATES = ("DRAFT", "PENDING_REVIEW", "REVIEWED", "REJECTED", "APPROVED", "PUBLISHED", "SUPERSEDED", "ARCHIVED")
TRANSITIONS: dict[str, tuple[str, ...]] = {
    "DRAFT": ("PENDING_REVIEW", "ARCHIVED"),
    "PENDING_REVIEW": ("REVIEWED", "REJECTED", "DRAFT"),
    "REVIEWED": ("APPROVED", "REJECTED", "PENDING_REVIEW"),
    "REJECTED": ("DRAFT", "ARCHIVED"),
    "APPROVED": ("PUBLISHED", "REJECTED", "ARCHIVED"),
    "PUBLISHED": ("SUPERSEDED", "ARCHIVED"),
    "SUPERSEDED": ("ARCHIVED",),
    "ARCHIVED": (),
}


class DocumentError(ValueError):
    """A stable code: the caller decides what to show, nothing leaks a path or a byte range."""


class DocumentMetadataV3(ContractModel):
    """What an administrator declares about a regulatory document. Only the title and authority are required:
    anything unknown stays unknown rather than being guessed."""

    schemaVersion: Literal["bm-regulation-document/1"]
    title: Annotated[str, Field(min_length=3, max_length=300)]
    issuingAuthority: Annotated[str, Field(min_length=2, max_length=200)]
    jurisdictionId: Annotated[str, Field(min_length=1, max_length=120)] | None = None
    category: Literal[CATEGORIES] = "OTHER"  # type: ignore[valid-type]
    documentVersion: Annotated[str, Field(min_length=1, max_length=40)] | None = None
    publicationDate: date | None = None
    effectiveFrom: date | None = None
    effectiveTo: date | None = None
    amendmentOf: Annotated[str, Field(min_length=1, max_length=120)] | None = None
    amendmentReferences: list[Annotated[str, Field(min_length=1, max_length=200)]] = Field(default_factory=list, max_length=50)
    sourceUrl: Annotated[str, Field(min_length=5, max_length=500)] | None = None
    language: Annotated[str, Field(min_length=2, max_length=20)] = "en"
    synthetic: StrictBool = False
    notes: Annotated[str, Field(max_length=2000)] | None = None

    @field_validator("sourceUrl")
    @classmethod
    def _http_only(cls, value: str | None) -> str | None:
        if value is not None and not value.startswith(("https://", "http://")):
            raise ValueError("sourceUrl must be an http(s) address")
        return value

    @model_validator(mode="after")
    def _dates_in_order(self) -> "DocumentMetadataV3":
        if self.effectiveFrom and self.effectiveTo and self.effectiveTo < self.effectiveFrom:
            raise ValueError("effectiveTo precedes effectiveFrom")
        return self


def safe_stored_name(title: str, checksum: str) -> str:
    """A storage name derived from the document itself: no client path, no traversal, no collision."""
    stem = SAFE_NAME.sub(" ", title).strip()[:80].strip(". ") or "document"
    return f"{stem} [{checksum[:16]}].pdf"


def read_pdf(content: bytes) -> dict:
    """Page-level text with per-page failures, the page count and the checksum.

    An encrypted or structurally broken PDF is refused; a page whose text cannot be extracted is recorded with
    its error so the gap is visible to a reviewer instead of looking like an empty page.
    """
    if len(content) == 0:
        raise DocumentError("DOCUMENT_EMPTY")
    if len(content) > MAX_UPLOAD_BYTES:
        raise DocumentError("DOCUMENT_TOO_LARGE")
    if not content.startswith(PDF_SIGNATURE):
        raise DocumentError("DOCUMENT_NOT_PDF")
    from io import BytesIO

    from pypdf import PdfReader
    from pypdf.errors import PyPdfError

    try:
        reader = PdfReader(BytesIO(content))
        if reader.is_encrypted:
            raise DocumentError("DOCUMENT_ENCRYPTED")
        page_objects = list(reader.pages)
    except DocumentError:
        raise
    except (PyPdfError, ValueError, OSError):
        raise DocumentError("DOCUMENT_UNREADABLE") from None
    if not page_objects:
        raise DocumentError("DOCUMENT_HAS_NO_PAGES")
    if len(page_objects) > MAX_PAGES:
        raise DocumentError("DOCUMENT_TOO_MANY_PAGES")

    pages, failures = [], []
    for number, page in enumerate(page_objects, start=1):
        try:
            text = page.extract_text() or ""
        except Exception as error:  # a broken page must not lose the rest of the document
            text = ""
            failures.append({"page": number, "error": type(error).__name__})
        pages.append({"page": number, "text": text, "characters": len(text),
                      "extractionFailed": any(f["page"] == number for f in failures)})
    empty = [p["page"] for p in pages if p["characters"] == 0 and not p["extractionFailed"]]
    return {
        "checksum": hashlib.sha256(content).hexdigest(),
        "sizeBytes": len(content),
        "pageCount": len(pages),
        "pages": pages,
        "extractionFailures": failures,
        # A scanned document extracts no text: it needs OCR before it can be cited, and is not silently accepted.
        "needsOcr": len(empty) == len(pages),
        "pagesWithoutText": empty,
    }


def register_document(content: bytes, metadata: DocumentMetadataV3, existing=()) -> dict:
    """Validate an upload and produce the record to store, or raise DocumentError with a stable code.

    ``existing`` are the records already held: a byte-identical document is a duplicate, and the same title,
    authority and version at a different checksum is a conflict a human must resolve.
    """
    read = read_pdf(content)
    checksum = read["checksum"]
    same_bytes = [d for d in existing if d.get("checksum") == checksum]
    if same_bytes:
        raise DocumentError("DOCUMENT_ALREADY_REGISTERED")
    key = (metadata.title.strip().lower(), metadata.issuingAuthority.strip().lower(),
           (metadata.documentVersion or "").strip().lower())
    clash = [d for d in existing
             if (str(d.get("title", "")).strip().lower(), str(d.get("issuingAuthority", "")).strip().lower(),
                 str(d.get("documentVersion") or "").strip().lower()) == key]
    if clash:
        raise DocumentError("DOCUMENT_VERSION_CONFLICT")
    return {
        "schemaVersion": "bm-regulation-document/1",
        "documentId": checksum,
        "checksum": checksum,
        "storedName": safe_stored_name(metadata.title, checksum),
        "sizeBytes": read["sizeBytes"],
        "pageCount": read["pageCount"],
        "needsOcr": read["needsOcr"],
        "pagesWithoutText": read["pagesWithoutText"],
        "extractionFailures": read["extractionFailures"],
        "state": "DRAFT",
        "pages": read["pages"],
        **metadata.model_dump(mode="json", exclude={"schemaVersion"}),
    }


def transition(current: str, target: str, *, actor: str, previous_actor: str | None = None,
               synthetic: bool = False, real_activation_authorised: bool = False) -> None:
    """Check one lifecycle move, or raise DocumentError.

    Publication is the guarded step: it needs a second administrator, and while real regulation activation is on
    hold only an explicitly synthetic document may be published.
    """
    if current not in STATES or target not in STATES:
        raise DocumentError("DOCUMENT_STATE_UNKNOWN")
    if target not in TRANSITIONS[current]:
        raise DocumentError("DOCUMENT_TRANSITION_NOT_ALLOWED")
    if target in ("REVIEWED", "APPROVED", "PUBLISHED") and previous_actor is not None and previous_actor == actor:
        raise DocumentError("SECOND_ADMINISTRATOR_REQUIRED")
    if target == "PUBLISHED" and not synthetic and not real_activation_authorised:
        raise DocumentError("REAL_DOCUMENT_ACTIVATION_ON_HOLD")


def page_text(record: dict, page: int) -> dict:
    """One page of a stored document, for a reviewer checking a rule against its source."""
    for item in record.get("pages", []):
        if item["page"] == page:
            return {"documentId": record["documentId"], "page": page, "text": item["text"],
                    "extractionFailed": item["extractionFailed"]}
    raise DocumentError("DOCUMENT_PAGE_NOT_FOUND")
