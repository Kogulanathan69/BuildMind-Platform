"""Adapts published constraint-set values for deterministic land & plan evaluators."""

from __future__ import annotations

from .contracts import ApplicableRegulatoryConstraints


def effective_max_footprint_area_m2(land_area_m2: float, buildable_area_m2: float, constraints: ApplicableRegulatoryConstraints | None) -> float:
    """Return the strictest buildable footprint area permitted under setbacks and plot coverage."""
    if constraints is None or constraints.maxPlotCoveragePercent is None:
        return buildable_area_m2
    coverage_cap = land_area_m2 * (constraints.maxPlotCoveragePercent / 100.0)
    return min(buildable_area_m2, coverage_cap)


def effective_max_total_gfa_m2(land_area_m2: float, constraints: ApplicableRegulatoryConstraints | None) -> float | None:
    """Return maximum allowed gross floor area under Floor Area Ratio (FAR), if specified."""
    if constraints is None or constraints.maxFloorAreaRatio is None:
        return None
    return land_area_m2 * constraints.maxFloorAreaRatio
