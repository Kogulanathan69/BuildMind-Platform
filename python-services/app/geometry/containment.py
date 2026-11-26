"""Geometric building-to-parcel containment in one explicit metric frame.

Containment is not setback compliance, legal boundary verification or proof of
the authority of the supplied land snapshot.
"""

from dataclasses import dataclass
from enum import StrEnum


class ContainmentStatus(StrEnum):
    CONTAINED = "CONTAINED"
    OUTSIDE = "OUTSIDE"
    CROSSES_BOUNDARY = "CROSSES_BOUNDARY"
    INVALID_PARCEL = "INVALID_PARCEL"
    INVALID_BUILDING = "INVALID_BUILDING"
    FRAME_MISMATCH = "FRAME_MISMATCH"
    LAND_EVIDENCE_UNAVAILABLE = "LAND_EVIDENCE_UNAVAILABLE"
    UNSUPPORTED = "UNSUPPORTED"


@dataclass(frozen=True)
class MetricGeometryInput:
    frame_id: str
    geometry: object


@dataclass(frozen=True)
class ContainmentResult:
    status: ContainmentStatus
    code: str
    contained: bool
    geometric_only: bool = True


def assess_building_containment(
    parcel: MetricGeometryInput | None,
    building: MetricGeometryInput,
    *,
    authoritative_land_evidence: bool,
) -> ContainmentResult:
    try:
        from shapely.geometry import MultiPolygon, Polygon
        from shapely.errors import ShapelyError
    except ImportError:
        return ContainmentResult(ContainmentStatus.UNSUPPORTED, "GEOMETRY_DEPENDENCY_UNAVAILABLE", False)

    if parcel is None or not authoritative_land_evidence:
        return ContainmentResult(
            ContainmentStatus.LAND_EVIDENCE_UNAVAILABLE, "CONFIRMED_LAND_EVIDENCE_UNAVAILABLE", False
        )
    if not parcel.frame_id or not building.frame_id or parcel.frame_id != building.frame_id:
        return ContainmentResult(ContainmentStatus.FRAME_MISMATCH, "COORDINATE_FRAME_MISMATCH", False)
    if isinstance(parcel.geometry, MultiPolygon) or isinstance(building.geometry, MultiPolygon):
        return ContainmentResult(ContainmentStatus.UNSUPPORTED, "MULTIPOLYGON_UNSUPPORTED", False)
    if not isinstance(parcel.geometry, Polygon):
        return ContainmentResult(ContainmentStatus.INVALID_PARCEL, "PARCEL_POLYGON_REQUIRED", False)
    if not isinstance(building.geometry, Polygon):
        return ContainmentResult(ContainmentStatus.INVALID_BUILDING, "BUILDING_POLYGON_REQUIRED", False)
    if parcel.geometry.is_empty or not parcel.geometry.is_valid or parcel.geometry.area <= 0:
        return ContainmentResult(ContainmentStatus.INVALID_PARCEL, "PARCEL_POLYGON_INVALID", False)
    if building.geometry.is_empty or not building.geometry.is_valid or building.geometry.area <= 0:
        return ContainmentResult(ContainmentStatus.INVALID_BUILDING, "BUILDING_POLYGON_INVALID", False)
    try:
        if parcel.geometry.covers(building.geometry):
            return ContainmentResult(ContainmentStatus.CONTAINED, "BUILDING_CONTAINED", True)
        if parcel.geometry.intersects(building.geometry):
            return ContainmentResult(
                ContainmentStatus.CROSSES_BOUNDARY, "BUILDING_CROSSES_PARCEL_BOUNDARY", False
            )
        return ContainmentResult(ContainmentStatus.OUTSIDE, "BUILDING_OUTSIDE_PARCEL", False)
    except ShapelyError:
        return ContainmentResult(ContainmentStatus.UNSUPPORTED, "CONTAINMENT_CHECK_INCONCLUSIVE", False)
