"""Resolves completeness and jurisdiction readiness of supplied applicable constraints."""

from __future__ import annotations

from .contracts import ApplicableRegulatoryConstraints


def resolve_constraint_gaps(constraints: ApplicableRegulatoryConstraints | None) -> list[str]:
    """Return missing/unresolved diagnostic codes without ever inventing default limits."""
    if constraints is None:
        return []
    gaps: list[str] = []
    if not constraints.jurisdictionId:
        gaps.append("REGULATION_JURISDICTION_UNRESOLVED")
    if constraints.unresolvedCategories:
        gaps.append("REGULATION_REVIEW_REQUIRED")
    return list(dict.fromkeys(gaps))
