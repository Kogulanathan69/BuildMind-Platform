"""Single authoritative regulatory compliance evaluator shared by feasibility, generation, and editing."""

from __future__ import annotations

from dataclasses import dataclass

from .applicability_evaluator import AREA_TOLERANCE_M2, check_land_program_applicability
from .constraint_adapter import effective_max_total_gfa_m2
from .constraint_resolver import resolve_constraint_gaps
from .contracts import ApplicableRegulatoryConstraints
from .geometry_validator import measure_floor_areas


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
    blocking: list[str] = []

    if constraints.maxFloors is not None and floor_count > constraints.maxFloors:
        blocking.append("FLOOR_COUNT_EXCEEDED")

    cov_pct = (ground_area / land_area_m2 * 100.0) if land_area_m2 > 0 else 0.0
    if constraints.maxPlotCoveragePercent is not None:
        max_cov_area = land_area_m2 * (constraints.maxPlotCoveragePercent / 100.0)
        if ground_area - max_cov_area > AREA_TOLERANCE_M2:
            blocking.append("PLOT_COVERAGE_EXCEEDED")

    far_val = (total_area / land_area_m2) if land_area_m2 > 0 else 0.0
    max_gfa = effective_max_total_gfa_m2(land_area_m2, constraints)
    if max_gfa is not None and total_area - max_gfa > AREA_TOLERANCE_M2:
        blocking.append("FLOOR_AREA_RATIO_EXCEEDED")

    return ComplianceVerdict(tuple(dict.fromkeys(blocking)), tuple(review_codes), land_area_m2, cov_pct, far_val)
