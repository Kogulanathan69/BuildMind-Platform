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
    parking_count: int | None = None,
    room_min_areas_and_widths: list[tuple[str, float, float]] | None = None,
) -> tuple[list[str], float]:
    """Return (blocking_codes, effective_buildable_area_m2) against applicable hard constraints."""
    if constraints is None:
        return [], buildable_area_m2

    blocking: list[str] = []
    if constraints.minPlotAreaM2 is not None and land_area_m2 + AREA_TOLERANCE_M2 < constraints.minPlotAreaM2:
        blocking.append("MIN_PLOT_AREA_NOT_MET")

    if constraints.maxFloors is not None and floor_count > constraints.maxFloors:
        blocking.append("FLOOR_COUNT_EXCEEDED")

    # Height is compared only with a supplied floor height: no default storey height is ever assumed
    # (V3 directive: no invented legal values). Without it, resolve_constraint_gaps reports review.
    if constraints.maxBuildingHeightM is not None and constraints.assumedFloorHeightM is not None:
        storey_h = constraints.assumedFloorHeightM
        if floor_count * storey_h - constraints.maxBuildingHeightM > AREA_TOLERANCE_M2:
            blocking.append("BUILDING_HEIGHT_EXCEEDED")

    effective_footprint = effective_max_footprint_area_m2(land_area_m2, buildable_area_m2, constraints)
    if constraints.maxPlotCoveragePercent is not None and ground_required_m2 - effective_footprint > AREA_TOLERANCE_M2:
        blocking.append("PLOT_COVERAGE_EXCEEDED")

    max_gfa = effective_max_total_gfa_m2(land_area_m2, constraints)
    if max_gfa is not None and total_required_m2 - max_gfa > AREA_TOLERANCE_M2:
        blocking.append("FLOOR_AREA_RATIO_EXCEEDED")

    if constraints.minParkingSpaces is not None and parking_count is not None and parking_count < constraints.minParkingSpaces:
        blocking.append("PARKING_REQUIREMENT_UNMET")

    if room_min_areas_and_widths:
        for rtype, rarea, rmin_dim in room_min_areas_and_widths:
            min_area = constraints.minRoomAreasM2.get(rtype)
            if min_area is not None and rarea + AREA_TOLERANCE_M2 < min_area:
                blocking.append("ROOM_MIN_DIMENSION_VIOLATION")
            if rtype == "staircase" and constraints.minStaircaseWidthM is not None and rmin_dim + AREA_TOLERANCE_M2 < constraints.minStaircaseWidthM:
                blocking.append("STAIRCASE_WIDTH_INSUFFICIENT")

    return list(dict.fromkeys(blocking)), effective_footprint
