"""Pydantic wire models & fixed diagnostic codes for M6 regulatory compliance."""

from __future__ import annotations

from pydantic import Field, StrictBool, StrictInt

from app.geometry.footprint.contracts import ContractModel

REGULATION_DIAGNOSTIC_MESSAGES: dict[str, str] = {
    "PLOT_COVERAGE_EXCEEDED": "The ground-floor building footprint exceeds the maximum permissible plot coverage.",
    "FLOOR_AREA_RATIO_EXCEEDED": "Total gross floor area exceeds the permissible floor area ratio (FAR).",
    "FLOOR_COUNT_EXCEEDED": "The requested or planned number of floors exceeds the permissible limit.",
    "BUILDING_HEIGHT_EXCEEDED": "Building height exceeds the maximum permissible limit.",
    "MIN_PLOT_AREA_NOT_MET": "Parcel land area is below the minimum required plot area.",
    "ROOM_MIN_DIMENSION_VIOLATION": "One or more rooms fail minimum area or dimension requirements.",
    "STAIRCASE_WIDTH_INSUFFICIENT": "Staircase clear width is below the minimum required dimension.",
    "PARKING_REQUIREMENT_UNMET": "Planned parking/garage spaces are fewer than the minimum requirement.",
    "NATURAL_LIGHTING_VENTILATION_INSUFFICIENT": "One or more habitable rooms lack an exterior window opening for natural light/ventilation.",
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
    assumedFloorHeightM: float | None = Field(default=None, gt=1.5, le=10.0, allow_inf_nan=False)
    maxFloors: StrictInt | None = Field(default=None, ge=1, le=20)
    minPlotAreaM2: float | None = Field(default=None, gt=0, allow_inf_nan=False)
    minStaircaseWidthM: float | None = Field(default=None, gt=0, le=10.0, allow_inf_nan=False)
    minParkingSpaces: StrictInt | None = Field(default=None, ge=0, le=100)
    minRoomAreasM2: dict[str, float] = Field(default_factory=dict, max_length=24)
    requireNaturalLightingWindow: StrictBool = False
    unresolvedCategories: list[str] = Field(default_factory=list, max_length=32)
