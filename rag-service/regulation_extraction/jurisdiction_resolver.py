"""Conservative jurisdiction resolver refusing cross-city substitution."""

from __future__ import annotations

import re

from .document_loader import VerifiedDocument
from .schemas import ApplicabilitySpec, ConditionExpr

_NAMED_PLACES = (
    "colombo",
    "jaffna",
    "kandy",
    "negombo",
    "galle",
    "maharagama",
    "dehiwala",
    "moratuwa",
    "matara",
    "kurunegala",
)
_ZONE_EXTRACT_RE = re.compile(r"(?i)\b(primary\s+residential|mixed\s+residential|low\s+density|high\s+density|commercial)\s+zone\b")


def resolve_jurisdiction(
    document: VerifiedDocument,
    excerpt: str,
    *,
    conditions: list[ConditionExpr] | None = None,
    unresolved_conditions: list[str] | None = None,
    default_country: str = "LK",
) -> ApplicabilitySpec:
    """Resolve jurisdiction strictly from verified document metadata; never infer or substitute across cities."""
    jurisdiction = document.jurisdiction.strip() if document.jurisdiction else None
    lower_jur = (jurisdiction or "").lower()
    lower_text = excerpt.lower()

    status: str = "UNRESOLVED"
    if jurisdiction and document.jurisdiction_verification_status.startswith("document_supported"):
        status = "AMBIGUOUS" if document.council_name_ambiguity else "DOCUMENT_SUPPORTED"

    # Cross-jurisdiction safety: if excerpt explicitly references a different municipality, mark AMBIGUOUS.
    mentioned = [place for place in _NAMED_PLACES if re.search(rf"\b{place}\b", lower_text)]
    if jurisdiction and any(place not in lower_jur for place in mentioned):
        status = "AMBIGUOUS"
    elif not jurisdiction and mentioned:
        # City/district name in prose alone never elevates to DOCUMENT_SUPPORTED.
        status = "UNRESOLVED"

    zone = document.zone
    zone_match = _ZONE_EXTRACT_RE.search(excerpt)
    if zone is None and zone_match is not None:
        zone = zone_match.group(1).strip().lower()

    building_use = next((str(c.value) for c in (conditions or []) if c.field == "building_use"), None)

    return ApplicabilitySpec(
        country=default_country,
        authority=document.authority,
        jurisdictionId=jurisdiction,
        district=document.district,
        zone=zone,
        buildingType=building_use,
        jurisdictionStatus=status,  # type: ignore[arg-type]
        conditions=list(conditions or []),
        unresolvedConditions=list(unresolved_conditions or []),
    )
