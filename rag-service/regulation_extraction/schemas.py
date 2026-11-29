"""Strict Pydantic contracts for structured regulation extraction (REG-01..REG-18)."""

from __future__ import annotations

from datetime import date
from typing import Annotated, Any, Literal

from pydantic import BaseModel, ConfigDict, Field, StrictBool, StrictInt, StringConstraints, model_validator

CategoryCode = Literal[
    "REG-01", "REG-02", "REG-03", "REG-04", "REG-05", "REG-06",
    "REG-07", "REG-08", "REG-09", "REG-10", "REG-11", "REG-12",
    "REG-13", "REG-14", "REG-15", "REG-16", "REG-17", "REG-18",
]

RuleType = Literal[
    "FRONT_SETBACK",
    "REAR_SETBACK",
    "SIDE_SETBACK",
    "MAX_PLOT_COVERAGE",
    "FLOOR_AREA_RATIO",
    "MAX_BUILDING_HEIGHT",
    "PERMITTED_FLOORS",
    "MIN_ROAD_WIDTH",
    "MIN_PLOT_AREA",
    "MIN_ROOM_DIMENSIONS",
    "NATURAL_LIGHTING",
    "VENTILATION",
    "STAIRCASE",
    "PARKING",
    "ACCESS",
    "BUILDING_SEPARATION",
    "ZONING_RESTRICTION",
    "SPECIAL_CONDITION",
]

CATEGORY_TO_RULE_TYPE: dict[str, RuleType] = {
    "REG-01": "FRONT_SETBACK",
    "REG-02": "REAR_SETBACK",
    "REG-03": "SIDE_SETBACK",
    "REG-04": "MAX_PLOT_COVERAGE",
    "REG-05": "FLOOR_AREA_RATIO",
    "REG-06": "MAX_BUILDING_HEIGHT",
    "REG-07": "PERMITTED_FLOORS",
    "REG-08": "MIN_ROAD_WIDTH",
    "REG-09": "MIN_PLOT_AREA",
    "REG-10": "MIN_ROOM_DIMENSIONS",
    "REG-11": "NATURAL_LIGHTING",
    "REG-12": "VENTILATION",
    "REG-13": "STAIRCASE",
    "REG-14": "PARKING",
    "REG-15": "ACCESS",
    "REG-16": "BUILDING_SEPARATION",
    "REG-17": "ZONING_RESTRICTION",
    "REG-18": "SPECIAL_CONDITION",
}

RULE_TYPE_TO_CATEGORY: dict[RuleType, CategoryCode] = {v: k for k, v in CATEGORY_TO_RULE_TYPE.items()}  # type: ignore[misc]

# Mapping from candidate rule types to existing constraints-0 (constraints.py) kinds where applicable.
RULE_TYPE_TO_CONSTRAINT_V0_KIND: dict[str, str] = {
    "FRONT_SETBACK": "FRONT_SETBACK_MIN",
    "REAR_SETBACK": "REAR_SPACE_MIN",
    "SIDE_SETBACK": "SIDE_SPACE_MIN",
    "MAX_PLOT_COVERAGE": "PLOT_COVERAGE_MAX",
    "FLOOR_AREA_RATIO": "FLOOR_AREA_RATIO_MAX",
    "MAX_BUILDING_HEIGHT": "BUILDING_HEIGHT_MAX",
    "PARKING": "PARKING_SPACES_MIN",
}

NormalizedUnit = Literal["m", "m2", "percent", "ratio", "count", "dimension_text"]
Comparator = Literal[">=", "<=", ">", "<", "==", "INFO"]
DocumentHash = Annotated[str, StringConstraints(pattern=r"^[a-f0-9]{64}$")]
Finite = Annotated[float, Field(allow_inf_nan=False)]


class _StrictModel(BaseModel):
    model_config = ConfigDict(extra="forbid")


class Measurement(_StrictModel):
    value: Finite
    unit: str = Field(min_length=1, max_length=40)


class ConstraintSpec(_StrictModel):
    operator: Comparator
    value: Finite
    unit: NormalizedUnit


class ConditionExpr(_StrictModel):
    field: str = Field(min_length=1, max_length=64)
    comparator: Literal["<", "<=", ">", ">=", "==", "IN", "TEXT"]
    value: Finite | str
    unit: str | None = Field(default=None, max_length=32)
    rawText: str | None = Field(default=None, max_length=400)


class ExceptionClause(_StrictModel):
    clause: str | None = Field(default=None, max_length=120)
    trigger: str = Field(min_length=1, max_length=120)
    description: str = Field(min_length=1, max_length=1000)


class ApplicabilitySpec(_StrictModel):
    country: str = Field(default="LK", min_length=2, max_length=8)
    authority: str | None = Field(default=None, max_length=200)
    jurisdictionId: str | None = Field(default=None, max_length=200)
    district: str | None = Field(default=None, max_length=120)
    zone: str | None = Field(default=None, max_length=120)
    buildingType: str | None = Field(default=None, max_length=120)
    jurisdictionStatus: Literal["DOCUMENT_SUPPORTED", "AMBIGUOUS", "UNRESOLVED"] = "UNRESOLVED"
    conditions: list[ConditionExpr] = Field(default_factory=list, max_length=16)
    unresolvedConditions: list[str] = Field(default_factory=list, max_length=16)


class RuleSourceEvidence(_StrictModel):
    documentId: DocumentHash | None = None
    documentName: str = Field(min_length=1, max_length=260)
    documentSha256: DocumentHash | None = None
    pdfPage: StrictInt | None = Field(default=None, ge=1)
    printedPage: str | None = Field(default=None, max_length=40)
    clause: str | None = Field(default=None, max_length=120)
    tableId: str | None = Field(default=None, max_length=120)
    rowHeader: str | None = Field(default=None, max_length=240)
    columnHeader: str | None = Field(default=None, max_length=240)
    startChar: StrictInt | None = Field(default=None, ge=0)
    endChar: StrictInt | None = Field(default=None, ge=1)
    originalText: str = Field(min_length=1, max_length=4000)

    @model_validator(mode="after")
    def _ordered_offsets(self) -> "RuleSourceEvidence":
        if self.startChar is not None and self.endChar is not None and self.endChar <= self.startChar:
            raise ValueError("endChar must follow startChar")
        return self


class CandidateRule(_StrictModel):
    schemaVersion: Literal["1.0"] = "1.0"
    ruleId: str = Field(min_length=3, max_length=100, pattern=r"^[A-Za-z0-9][A-Za-z0-9._:-]{2,99}$")
    category: CategoryCode
    ruleType: RuleType
    description: str = Field(min_length=1, max_length=1000)
    constraint: ConstraintSpec
    originalMeasurement: Measurement
    applicability: ApplicabilitySpec
    exceptions: list[ExceptionClause] = Field(default_factory=list, max_length=16)
    source: RuleSourceEvidence
    effectiveFrom: date | None = None
    effectiveTo: date | None = None
    extractionMethod: Literal["DETERMINISTIC", "TABLE", "AI_ASSISTED", "HYBRID"] = "DETERMINISTIC"
    reviewStatus: Literal["PENDING", "NEEDS_CORRECTION"] = "PENDING"
    legalStatusVerified: Literal[False] = False
    active: Literal[False] = False
    requiresManualReview: StrictBool = True
    synthetic: StrictBool = False
    duplicateOf: str | None = None
    conflictIds: list[str] = Field(default_factory=list)
    warnings: list[str] = Field(default_factory=list)

    @model_validator(mode="after")
    def _verify_category_and_dates(self) -> "CandidateRule":
        expected = CATEGORY_TO_RULE_TYPE[self.category]
        if self.ruleType != expected:
            raise ValueError(f"ruleType {self.ruleType} does not match category {self.category}")
        if self.effectiveFrom is not None and self.effectiveTo is not None and self.effectiveTo < self.effectiveFrom:
            raise ValueError("effectiveTo precedes effectiveFrom")
        return self


class QuarantinedCandidate(_StrictModel):
    candidateSummary: dict[str, Any]
    reasons: list[str] = Field(min_length=1)
    sourcePage: StrictInt | None = Field(default=None, ge=1)
    rawExcerpt: str | None = Field(default=None, max_length=500)


class ConflictFlag(_StrictModel):
    conflictId: str = Field(min_length=3, max_length=80)
    conflictType: Literal[
        "VALUE_MISMATCH",
        "EFFECTIVE_DATE_OVERLAP",
        "JURISDICTION_OVERLAP",
        "EXCEPTION_CONTRADICTION",
        "SUPERSEDED_UNCERTAIN",
    ]
    ruleIds: list[str] = Field(min_length=2)
    ruleType: RuleType
    jurisdictionId: str | None = None
    reason: str = Field(min_length=1, max_length=500)
    resolutionStatus: Literal["UNRESOLVED_CONFLICT"] = "UNRESOLVED_CONFLICT"


class ExtractionJobResult(_StrictModel):
    jobId: str
    documentId: str
    documentName: str
    corpusProfile: str
    synthetic: bool
    legalStatusVerified: Literal[False] = False
    publishedCount: Literal[0] = 0
    candidateCount: int
    quarantinedCount: int
    conflictCount: int
    duplicateCount: int
    candidates: list[CandidateRule]
    quarantined: list[QuarantinedCandidate]
    conflicts: list[ConflictFlag]
    warnings: list[str] = Field(default_factory=list)
