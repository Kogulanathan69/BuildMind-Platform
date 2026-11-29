"""Pydantic wire models & fixed diagnostic codes for M6 regulatory compliance."""

from __future__ import annotations

from pydantic import Field, StrictBool, StrictInt

from app.geometry.footprint.contracts import ContractModel

REGULATION_DIAGNOSTIC_MESSAGES: dict[str, str] = {
    "PLOT_COVERAGE_EXCEEDED": "The ground-floor building footprint exceeds the maximum permissible plot coverage.",
    "FLOOR_AREA_RATIO_EXCEEDED": "Total gross floor area exceeds the permissible floor area ratio (FAR).",
    "FLOOR_COUNT_EXCEEDED": "The requested or planned number of floors exceeds the permissible limit.",
    "BUILDING_HEIGHT_EXCEEDED": "Building height exceeds the maximum permissible limit.",
    "REGULATION_JURISDICTION_UNRESOLVED": "Planning jurisdiction could not be verified for applicable constraints.",
    "REGULATION_EDGE_ROLE_UNRESOLVED": "Parcel front, rear, and side edge roles are unresolved for accurate setback checks.",
    "REGULATION_REVIEW_REQUIRED": "One or more required regulatory categories remain unverified or unresolved.",
}


class ApplicableRegulatoryConstraints(ContractModel):
    """Approved, version-pinned regulatory parameters supplied cleanly by C# orchestration."""

    jurisdictionId: str | None = Field(default=None, min_length=1, max_length=200)
    constraintSetVersion: str | None = Field(default=None, min_length=1, max_length=128)
    legalStatusVerified: StrictBool = False
    maxPlotCoveragePercent: float | None = Field(default=None, gt=0, le=100, allow_inf_nan=False)
    maxFloorAreaRatio: float | None = Field(default=None, gt=0, le=100, allow_inf_nan=False)
    maxBuildingHeightM: float | None = Field(default=None, gt=0, le=1000, allow_inf_nan=False)
    maxFloors: StrictInt | None = Field(default=None, ge=1, le=20)
    unresolvedCategories: list[str] = Field(default_factory=list, max_length=32)
