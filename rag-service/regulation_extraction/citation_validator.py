"""Source citation validator reusing verified document pages and exact substring offsets."""

from __future__ import annotations

from .document_loader import VerifiedDocument
from .schemas import CandidateRule


def validate_source_citation(candidate: CandidateRule, document: VerifiedDocument) -> list[str]:
    """Return error codes if source citation fails identity or exact page reconstruction."""
    errors: list[str] = []
    src = candidate.source
    if src.documentId != document.document_id:
        errors.append("REGULATION_SOURCE_UNVERIFIED")
    if src.documentSha256 != document.document_sha256:
        errors.append("REGULATION_SOURCE_UNVERIFIED")
    if src.pdfPage is None:
        errors.append("REGULATION_CITATION_INVALID")
        return errors
    page_text = document.page_text(src.pdfPage)
    if page_text is None:
        errors.append("REGULATION_CITATION_INVALID")
        return errors

    if src.startChar is not None and src.endChar is not None:
        if src.endChar > len(page_text) or page_text[src.startChar:src.endChar] != src.originalText:
            errors.append("REGULATION_CITATION_INVALID")
    elif src.originalText not in page_text:
        errors.append("REGULATION_CITATION_INVALID")
    return list(dict.fromkeys(errors))
