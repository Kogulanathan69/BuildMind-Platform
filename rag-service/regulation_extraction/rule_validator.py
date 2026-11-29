"""Candidate rule integrity and quarantine validation."""

from __future__ import annotations

from pydantic import ValidationError

from .citation_validator import validate_source_citation
from .document_loader import VerifiedDocument
from .schemas import CandidateRule, QuarantinedCandidate


def validate_candidates(
    raw_candidates: list[CandidateRule | dict],
    document: VerifiedDocument,
) -> tuple[list[CandidateRule], list[QuarantinedCandidate]]:
    """Validate schema, review invariants, and exact source reconstruction; quarantine invalid items."""
    valid: list[CandidateRule] = []
    quarantined: list[QuarantinedCandidate] = []

    for item in raw_candidates:
        try:
            if isinstance(item, dict):
                if item.get("reviewStatus", "PENDING") not in ("PENDING", "NEEDS_CORRECTION"):
                    raise ValueError("NON_PENDING_REVIEW_STATUS_FORBIDDEN")
                if item.get("legalStatusVerified", False) is not False or item.get("active", False) is not False:
                    raise ValueError("AUTO_VERIFICATION_OR_ACTIVATION_FORBIDDEN")
                candidate = CandidateRule.model_validate(item)
            else:
                candidate = CandidateRule.model_validate(item.model_dump())
        except (ValidationError, ValueError) as exc:
            raw_dict = item if isinstance(item, dict) else item.model_dump()
            quarantined.append(
                QuarantinedCandidate(
                    candidateSummary={"ruleId": raw_dict.get("ruleId"), "ruleType": raw_dict.get("ruleType")},
                    reasons=[str(exc)[:240] or "REGULATION_RULE_INCOMPLETE"],
                    sourcePage=(raw_dict.get("source") or {}).get("pdfPage") if isinstance(raw_dict.get("source"), dict) else None,
                    rawExcerpt=str(((raw_dict.get("source") or {}).get("originalText") or ""))[:400] or None,
                )
            )
            continue

        citation_errors = validate_source_citation(candidate, document)
        if citation_errors:
            quarantined.append(
                QuarantinedCandidate(
                    candidateSummary={"ruleId": candidate.ruleId, "ruleType": candidate.ruleType},
                    reasons=citation_errors,
                    sourcePage=candidate.source.pdfPage,
                    rawExcerpt=candidate.source.originalText[:400],
                )
            )
            continue

        valid.append(candidate)

    return valid, quarantined
