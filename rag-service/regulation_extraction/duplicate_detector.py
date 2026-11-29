"""Deterministic duplicate detector across extracted candidate rules."""

from __future__ import annotations

from .schemas import CandidateRule


def _signature(rule: CandidateRule) -> tuple:
    cond_key = tuple(
        sorted((c.field, c.comparator, str(c.value), c.unit or "") for c in rule.applicability.conditions)
    )
    return (
        rule.ruleType,
        rule.constraint.operator,
        rule.constraint.value,
        rule.constraint.unit,
        rule.applicability.jurisdictionId or "",
        rule.applicability.zone or "",
        cond_key,
    )


def detect_duplicates(candidates: list[CandidateRule]) -> tuple[list[CandidateRule], int]:
    """Flag duplicate extracted rules via duplicateOf while keeping audit visibility."""
    first_seen: dict[tuple, str] = {}
    updated: list[CandidateRule] = []
    duplicate_count = 0
    for rule in candidates:
        sig = _signature(rule)
        canonical_id = first_seen.get(sig)
        if canonical_id is None:
            first_seen[sig] = rule.ruleId
            updated.append(rule)
        else:
            duplicate_count += 1
            warnings = [*rule.warnings, f"Duplicate normalized rule matching {canonical_id}."]
            updated.append(rule.model_copy(update={"duplicateOf": canonical_id, "warnings": list(dict.fromkeys(warnings))}))
    return updated, duplicate_count
