"""Single authoritative regulatory compliance evaluator shared by feasibility, generation, and editing."""

from __future__ import annotations

from dataclasses import dataclass

from .applicability_evaluator import AREA_TOLERANCE_M2, check_land_program_applicability
from .constraint_adapter import effective_max_total_gfa_m2
from .constraint_resolver import resolve_constraint_gaps
from .contracts import ApplicableRegulatoryConstraints
from .geometry_validator import inspect_plan_metrics, measure_floor_areas


@dataclass(frozen=True)
class ComplianceVerdict:
    blocking_codes: tuple[str, ...]
    review_codes: tuple[str, ...]
    effective_buildable_area_m2: float
    coverage_percent: float | None = None
    floor_area_ratio: float | None = None

    @property
    def compliant(self) -> bool:
        return not self.blocking_codes and not self.review_codes


def evaluate_feasibility_constraints(
    *,
    land_area_m2: float,
    buildable_area_m2: float,
    ground_required_m2: float,
    total_required_m2: float,
    floor_count: int,
    constraints: ApplicableRegulatoryConstraints | None,
    parking_count: int | None = None,
    room_min_areas_and_widths: list[tuple[str, float, float]] | None = None,
) -> ComplianceVerdict:
    if constraints is None:
        return ComplianceVerdict((), (), buildable_area_m2)

    review_codes = resolve_constraint_gaps(constraints)
    blocking, eff_footprint = check_land_program_applicability(
        land_area_m2=land_area_m2,
        buildable_area_m2=buildable_area_m2,
        ground_required_m2=ground_required_m2,
        total_required_m2=total_required_m2,
        floor_count=floor_count,
        constraints=constraints,
        parking_count=parking_count,
        room_min_areas_and_widths=room_min_areas_and_widths,
    )
    cov = (ground_required_m2 / land_area_m2 * 100.0) if land_area_m2 > 0 else None
    far = (total_required_m2 / land_area_m2) if land_area_m2 > 0 else None
    return ComplianceVerdict(tuple(blocking), tuple(review_codes), eff_footprint, cov, far)


def evaluate_plan_compliance(
    *,
    land_area_m2: float,
    floors: list[dict | object],
    constraints: ApplicableRegulatoryConstraints | None,
) -> ComplianceVerdict:
    if constraints is None:
        return ComplianceVerdict((), (), land_area_m2)

    review_codes = resolve_constraint_gaps(constraints)
    ground_area, total_area, floor_count = measure_floor_areas(floors)
    garage_count, room_stats, all_habitable_lit = inspect_plan_metrics(floors)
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

    cov_pct = (ground_area / land_area_m2 * 100.0) if land_area_m2 > 0 else 0.0
    if constraints.maxPlotCoveragePercent is not None:
        max_cov_area = land_area_m2 * (constraints.maxPlotCoveragePercent / 100.0)
        if ground_area - max_cov_area > AREA_TOLERANCE_M2:
            blocking.append("PLOT_COVERAGE_EXCEEDED")

    far_val = (total_area / land_area_m2) if land_area_m2 > 0 else 0.0
    max_gfa = effective_max_total_gfa_m2(land_area_m2, constraints)
    if max_gfa is not None and total_area - max_gfa > AREA_TOLERANCE_M2:
        blocking.append("FLOOR_AREA_RATIO_EXCEEDED")

    if constraints.minParkingSpaces is not None and garage_count < constraints.minParkingSpaces:
        blocking.append("PARKING_REQUIREMENT_UNMET")

    for rtype, rarea, rmin_dim in room_stats:
        min_area = constraints.minRoomAreasM2.get(rtype)
        if min_area is not None and rarea + AREA_TOLERANCE_M2 < min_area:
            blocking.append("ROOM_MIN_DIMENSION_VIOLATION")
        if rtype == "staircase" and constraints.minStaircaseWidthM is not None and rmin_dim + AREA_TOLERANCE_M2 < constraints.minStaircaseWidthM:
            blocking.append("STAIRCASE_WIDTH_INSUFFICIENT")

    if constraints.requireNaturalLightingWindow and not all_habitable_lit:
        blocking.append("NATURAL_LIGHTING_VENTILATION_INSUFFICIENT")

    return ComplianceVerdict(tuple(dict.fromkeys(blocking)), tuple(review_codes), land_area_m2, cov_pct, far_val)
