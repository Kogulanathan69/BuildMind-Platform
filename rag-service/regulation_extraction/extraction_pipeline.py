"""End-to-end extraction workflow coordinator preserving PENDING/inactive guarantees."""

from __future__ import annotations

import hashlib
from typing import Callable

from .condition_parser import parse_conditions
from .config import ExtractionConfig
from .conflict_detector import flag_conflicts
from .document_loader import VerifiedDocument
from .duplicate_detector import detect_duplicates
from .exception_parser import parse_exceptions
from .jurisdiction_resolver import resolve_jurisdiction
from .review_exporter import export_review_package
from .rule_extractor import extract_candidate_rules
from .rule_validator import validate_candidates
from .schemas import CandidateRule, ExtractionJobResult, QuarantinedCandidate
from .section_detector import detect_sections
from .table_extractor import extract_tables


class ExtractionPipeline:
    """Orchestrates Stages 1-12 of regulation extraction; never publishes or certifies rules."""

    def __init__(self, config: ExtractionConfig | None = None) -> None:
        self.config = config or ExtractionConfig()

    def extract_document(
        self,
        document: VerifiedDocument,
        *,
        ai_callback: Callable[[str], str] | None = None,
    ) -> ExtractionJobResult:
        if len(document.pages) > self.config.max_pages_per_document:
            raise ValueError("Document page count exceeds configured extraction bound.")

        sections = detect_sections(document, max_pages=self.config.max_pages_per_document)
        tables = extract_tables(document, max_rows=self.config.max_table_rows)

        raw_candidates, ai_warnings = extract_candidate_rules(
            document,
            sections,
            tables,
            config=self.config,
            ai_callback=ai_callback,
        )
        valid_candidates, quarantined = validate_candidates(list(raw_candidates), document)

        deduped, duplicate_count = detect_duplicates(valid_candidates)
        flagged, conflicts = flag_conflicts(deduped)

        job_hash = hashlib.sha256(
            f"{document.document_id}:{document.record_sha256}:{self.config.ai_provider}".encode()
        ).hexdigest()[:16]
        warnings = list(dict.fromkeys([*document.warnings, *ai_warnings]))
        if document.synthetic:
            warnings.insert(0, "SYNTHETIC_EXTRACTION_ONLY: extracted rules are synthetic test candidates, never real law.")

        return ExtractionJobResult(
            jobId=f"ext-{job_hash}",
            documentId=document.document_id,
            documentName=document.document_name,
            corpusProfile="synthetic" if document.synthetic else "verified-corpus",
            synthetic=document.synthetic,
            legalStatusVerified=False,
            publishedCount=0,
            candidateCount=len(flagged),
            quarantinedCount=len(quarantined),
            conflictCount=len(conflicts),
            duplicateCount=duplicate_count,
            candidates=flagged,
            quarantined=quarantined,
            conflicts=conflicts,
            warnings=warnings,
        )

    def extract_and_export(
        self,
        document: VerifiedDocument,
        *,
        ai_callback: Callable[[str], str] | None = None,
    ) -> dict:
        return export_review_package(self.extract_document(document, ai_callback=ai_callback))


def extract_document_rules(
    document: VerifiedDocument,
    *,
    config: ExtractionConfig | None = None,
    ai_callback: Callable[[str], str] | None = None,
) -> ExtractionJobResult:
    """Functional entrypoint returning PENDING, unverified candidate rules."""
    return ExtractionPipeline(config=config).extract_document(document, ai_callback=ai_callback)
