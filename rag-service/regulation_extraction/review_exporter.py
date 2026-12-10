"""Review package exporter preparing PENDING candidates for human/admin approval workflows."""

from __future__ import annotations

from typing import Any

from .schemas import CandidateRule, ExtractionJobResult, RULE_TYPE_TO_CONSTRAINT_V0_KIND


def to_unreviewed_v0_constraint_row(rule: CandidateRule) -> dict[str, Any] | None:
    """Project compatible candidates to UNREVIEWED constraints-0 draft rows for human verification tooling."""
    v0_kind = RULE_TYPE_TO_CONSTRAINT_V0_KIND.get(rule.ruleType)
    if v0_kind is None or rule.duplicateOf is not None or rule.conflictIds:
        return None
    if rule.applicability.jurisdictionId is None or rule.applicability.jurisdictionStatus != "DOCUMENT_SUPPORTED":
        return None
    if rule.source.documentId is None or rule.source.pdfPage is None:
        return None
    if rule.source.startChar is None or rule.source.endChar is None:
        return None

    return {
        "constraint_id": rule.ruleId.lower(),
        "jurisdiction": rule.applicability.jurisdictionId,
        "kind": v0_kind,
        "comparator": rule.constraint.operator,
        "value": rule.constraint.value,
        "unit": rule.constraint.unit,
        "applies_to": "residential",
        "conditions": [],
        "review_status": "UNREVIEWED",
        "reviewer_role": None,
        "reviewer_id": None,
        "review_reference": None,
        "reviewed_at": None,
        "source": {
            "document_id": rule.source.documentId,
            "page": rule.source.pdfPage,
            "start_char": rule.source.startChar,
            "end_char": rule.source.endChar,
            "excerpt": rule.source.originalText,
        },
    }


def export_review_package(job: ExtractionJobResult) -> dict[str, Any]:
    """Export non-active PENDING candidate rules, conflicts, and quarantine report for reviewer UI / proposal creation."""
    v0_drafts = [row for c in job.candidates if (row := to_unreviewed_v0_constraint_row(c)) is not None]
    return {
        "schemaVersion": "1.0",
        "jobId": job.jobId,
        "documentId": job.documentId,
        "documentName": job.documentName,
        "synthetic": job.synthetic,
        "legalStatusVerified": False,
        "active": False,
        "reviewSummary": {
            "pendingReviewCount": len(job.candidates),
            "quarantinedCount": job.quarantinedCount,
            "conflictCount": job.conflictCount,
            "duplicateCount": job.duplicateCount,
            "v0UnreviewedDraftCount": len(v0_drafts),
        },
        "candidates": [c.model_dump(mode="json") for c in job.candidates],
        "quarantined": [q.model_dump(mode="json") for q in job.quarantined],
        "conflicts": [f.model_dump(mode="json") for f in job.conflicts],
        "v0UnreviewedDrafts": v0_drafts,
        "warnings": list(job.warnings),
    }
