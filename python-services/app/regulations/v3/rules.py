"""Approved, versioned structured regulation rules (V3 Module 04).

A rule reaches calculations only through :func:`authoritative_rules`. That gate enforces the review
lifecycle (official PDF → candidate → human review → approved version → controlled publication)
and the STEP 8B / G06 hold: a rule that is not marked ``synthetic`` is refused unless real-rule
activation has been explicitly authorised by the caller. No code path supplies default legal values.
"""

from __future__ import annotations

from datetime import date
from typing import Literal

from pydantic import BaseModel, ConfigDict, Field, StrictBool, StrictInt, model_validator

SCHEMA_VERSION = "bm-rule/3.0"

RuleCategory = Literal[
    "SETBACK_FRONT",
    "SETBACK_REAR",
    "SETBACK_SIDE",
    "ROAD_RESERVATION",
    "PLOT_COVERAGE_MAX",
    "FLOOR_AREA_RATIO_MAX",
    "BUILDING_HEIGHT_MAX",
    "FLOOR_COUNT_MAX",
    "MIN_PLOT_AREA",
    "MIN_ROOM_AREA",
    "MIN_ROOM_WIDTH",
    "MIN_STAIR_WIDTH",
    "MIN_PARKING_SPACES",
]

# The unit each category must be expressed in after normalisation. A rule in another unit is rejected,
# never silently converted here (conversion belongs to the extraction/unit-normaliser stage).
CATEGORY_UNITS: dict[str, str] = {
    "SETBACK_FRONT": "m",
    "SETBACK_REAR": "m",
    "SETBACK_SIDE": "m",
    "ROAD_RESERVATION": "m",
    "PLOT_COVERAGE_MAX": "percent",
    "FLOOR_AREA_RATIO_MAX": "ratio",
    "BUILDING_HEIGHT_MAX": "m",
    "FLOOR_COUNT_MAX": "count",
    "MIN_PLOT_AREA": "m2",
    "MIN_ROOM_AREA": "m2",
    "MIN_ROOM_WIDTH": "m",
    "MIN_STAIR_WIDTH": "m",
    "MIN_PARKING_SPACES": "count",
}

# Direction of the limit: a value must be >= a minimum, <= a maximum.
CATEGORY_OPERATORS: dict[str, str] = {
    "SETBACK_FRONT": ">=",
    "SETBACK_REAR": ">=",
    "SETBACK_SIDE": ">=",
    "ROAD_RESERVATION": ">=",
    "PLOT_COVERAGE_MAX": "<=",
    "FLOOR_AREA_RATIO_MAX": "<=",
    "BUILDING_HEIGHT_MAX": "<=",
    "FLOOR_COUNT_MAX": "<=",
    "MIN_PLOT_AREA": ">=",
    "MIN_ROOM_AREA": ">=",
    "MIN_ROOM_WIDTH": ">=",
    "MIN_STAIR_WIDTH": ">=",
    "MIN_PARKING_SPACES": ">=",
}


class _Strict(BaseModel):
    model_config = ConfigDict(extra="forbid", frozen=True, allow_inf_nan=False)


class RuleSource(_Strict):
    documentId: str = Field(min_length=1, max_length=200)
    documentVersion: str = Field(min_length=1, max_length=64)
    issuingAuthority: str = Field(min_length=1, max_length=200)
    pdfPage: StrictInt = Field(ge=1)
    clause: str | None = Field(default=None, max_length=120)
    originalText: str = Field(min_length=1, max_length=4000)


class RuleApplicability(_Strict):
    """Conditions a project must meet. ``None`` means the rule does not restrict that attribute."""

    jurisdictionIds: tuple[str, ...] = Field(min_length=1, max_length=32)
    zones: tuple[str, ...] | None = None
    buildingUses: tuple[str, ...] | None = None
    buildingTypes: tuple[str, ...] | None = None
    roadClasses: tuple[str, ...] | None = None
    roomTypes: tuple[str, ...] | None = None
    minFloors: StrictInt | None = Field(default=None, ge=1, le=50)
    maxFloors: StrictInt | None = Field(default=None, ge=1, le=50)
    minPlotAreaM2: float | None = Field(default=None, gt=0)
    maxPlotAreaM2: float | None = Field(default=None, gt=0)


class ReviewRecord(_Strict):
    status: Literal["APPROVED"]
    reviewerId: str = Field(min_length=1, max_length=120)
    reviewedOn: date
    evidenceNote: str = Field(min_length=1, max_length=2000)


class ApprovedRule(_Strict):
    schemaVersion: Literal["bm-rule/3.0"] = SCHEMA_VERSION
    ruleId: str = Field(min_length=3, max_length=100, pattern=r"^[A-Za-z0-9][A-Za-z0-9._:-]{2,99}$")
    version: StrictInt = Field(ge=1)
    category: RuleCategory
    operator: Literal["<=", ">="]
    value: float = Field(ge=0)
    unit: Literal["m", "m2", "percent", "ratio", "count"]
    applicability: RuleApplicability
    exceptions: tuple[str, ...] = Field(default=(), max_length=16)
    source: RuleSource
    effectiveFrom: date
    effectiveTo: date | None = None
    review: ReviewRecord
    publication: Literal["PUBLISHED", "UNPUBLISHED"]
    synthetic: StrictBool

    @model_validator(mode="after")
    def _consistent(self) -> ApprovedRule:
        if self.unit != CATEGORY_UNITS[self.category]:
            raise ValueError(f"{self.category} must be expressed in {CATEGORY_UNITS[self.category]}")
        if self.operator != CATEGORY_OPERATORS[self.category]:
            raise ValueError(f"{self.category} requires operator {CATEGORY_OPERATORS[self.category]}")
        if self.category == "PLOT_COVERAGE_MAX" and not 0 < self.value <= 100:
            raise ValueError("coverage must be within (0, 100] percent")
        if self.unit == "count" and self.value != int(self.value):
            raise ValueError("count rules must be whole numbers")
        if self.effectiveTo is not None and self.effectiveTo <= self.effectiveFrom:
            raise ValueError("effectiveTo must be after effectiveFrom")
        a = self.applicability
        if a.minFloors is not None and a.maxFloors is not None and a.minFloors > a.maxFloors:
            raise ValueError("applicability floor range is empty")
        return self

    @property
    def key(self) -> tuple[str, int]:
        return (self.ruleId, self.version)


class RuleRefusal(_Strict):
    ruleId: str
    version: int
    reason: Literal["NOT_PUBLISHED", "REAL_RULE_ACTIVATION_NOT_AUTHORISED", "SUPERSEDED_VERSION"]


def authoritative_rules(
    rules: list[ApprovedRule] | tuple[ApprovedRule, ...],
    *,
    real_rule_activation_authorised: bool = False,
) -> tuple[tuple[ApprovedRule, ...], tuple[RuleRefusal, ...]]:
    """Return the rules calculations may use, plus an explicit record of every refusal.

    Only the highest published version of each ``ruleId`` survives. Real (non-synthetic) rules are
    refused while STEP 8B / G06 is on hold. The caller must state the authorisation explicitly, and the
    default is the hold.
    """
    usable: dict[str, ApprovedRule] = {}
    refused: list[RuleRefusal] = []
    for rule in sorted(rules, key=lambda r: r.key):
        if rule.publication != "PUBLISHED":
            refused.append(RuleRefusal(ruleId=rule.ruleId, version=rule.version, reason="NOT_PUBLISHED"))
            continue
        if not rule.synthetic and not real_rule_activation_authorised:
            refused.append(
                RuleRefusal(ruleId=rule.ruleId, version=rule.version, reason="REAL_RULE_ACTIVATION_NOT_AUTHORISED")
            )
            continue
        previous = usable.get(rule.ruleId)
        if previous is not None:
            refused.append(
                RuleRefusal(ruleId=previous.ruleId, version=previous.version, reason="SUPERSEDED_VERSION")
            )
        usable[rule.ruleId] = rule
    return tuple(sorted(usable.values(), key=lambda r: r.key)), tuple(refused)


def check_rule_payload(payload: dict) -> dict:
    """Structural check of one bm-rule/3.0 payload before an administrator registers it (WP15 rule review).

    Returns ``{"valid": bool, "errors": [...], "synthetic": bool | None}``. A payload is checked as UNPUBLISHED:
    publication is an audited store action, never a field the author sets. Real (non-synthetic) rules are reported
    as ``REAL_RULE_ACTIVATION_ON_HOLD`` (STEP 8B / G06). Passing this check is not legal verification.
    """
    from pydantic import ValidationError

    if not isinstance(payload, dict):
        return {"valid": False, "errors": [{"code": "PAYLOAD_NOT_OBJECT"}], "synthetic": None}
    if payload.get("publication") not in (None, "UNPUBLISHED"):
        return {"valid": False, "errors": [{"code": "PUBLICATION_NOT_AUTHOR_SETTABLE"}], "synthetic": None}
    try:
        rule = ApprovedRule.model_validate({**payload, "publication": "UNPUBLISHED"})
    except ValidationError as error:
        return {"valid": False, "synthetic": None, "errors": [
            {"code": "SCHEMA_INVALID", "path": ".".join(str(p) for p in e["loc"]), "message": e["msg"][:200]}
            for e in error.errors()[:20]]}
    if not rule.synthetic:
        return {"valid": False, "errors": [{"code": "REAL_RULE_ACTIVATION_ON_HOLD"}], "synthetic": False}
    return {"valid": True, "errors": [], "synthetic": True, "ruleId": rule.ruleId, "version": rule.version,
            "category": rule.category}
