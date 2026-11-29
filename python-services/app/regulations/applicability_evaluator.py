"""Parcel-level applicability evaluation for floors, coverage, and gross floor area."""

from __future__ import annotations

from .constraint_adapter import effective_max_footprint_area_m2, effective_max_total_gfa_m2
from .contracts import ApplicableRegulatoryConstraints

AREA_TOLERANCE_M2 = 1e-4


def check_land_program_applicability(
    *,
    land_area_m2: float,
    buildable_area_m2: float,
    ground_required_m2: float,
    total_required_m2: float,
    floor_count: int,
    constraints: ApplicableRegulatoryConstraints | None,
) -> tuple[list[str], float]:
    """Return (blocking_codes, effective_buildable_area_m2) against applicable hard constraints."""
    if constraints is None:
        return [], buildable_area_m2

    blocking: list[str] = []
    if constraints.maxFloors is not None and floor_count > constraints.maxFloors:
        blocking.append("FLOOR_COUNT_EXCEEDED")

    effective_footprint = effective_max_footprint_area_m2(land_area_m2, buildable_area_m2, constraints)
    if constraints.maxPlotCoveragePercent is not None and ground_required_m2 - effective_footprint > AREA_TOLERANCE_M2:
        blocking.append("PLOT_COVERAGE_EXCEEDED")

    max_gfa = effective_max_total_gfa_m2(land_area_m2, constraints)
    if max_gfa is not None and total_required_m2 - max_gfa > AREA_TOLERANCE_M2:
        blocking.append("FLOOR_AREA_RATIO_EXCEEDED")

    return list(dict.fromkeys(blocking)), effective_footprint
