"""Opt-in validation of the synthetic M2 exterior-only handoff."""

from dataclasses import dataclass
from math import isfinite
from uuid import UUID

from pydantic import ValidationError
from pyproj import Transformer
from pyproj.exceptions import ProjError

from app.geometry.footprint.parcel import MAX_EXTERIOR_EDGES, ParcelError
from app.geometry.land.crs import normalize_land_crs
from app.geometry.land.validation import LandGeometryError
from jc01_support import Binding, digest, edge_order, geometry_vector, parcel

Point = tuple[float, float]
Ring = tuple[Point, ...]
Registry = tuple[tuple[UUID, tuple[Point, Point]], ...]
FIXTURE_CRS = ("EPSG:4326", "EPSG:32644")


class HandoffError(ValueError):
    """Fixed experimental diagnostic for a rejected handoff."""


@dataclass(frozen=True)
class CheckedHandoff:
    local_exterior: Ring
    source_edge_ids: tuple[UUID, ...]
    normalized_edge_ids: tuple[UUID, ...]
    geometry_digest: str


def validate_handoff(
    expected: Binding,
    evidence: Binding,
    source: Ring,
    projected: Ring,
    registry: Registry,
    claimed_digest: str,
    *,
    split_lineage: object = None,
) -> CheckedHandoff:
    """Check evidence against caller-selected frame and exact fixture ordinates."""
    frame = evidence.frame
    if any(
        not isinstance(value, UUID) or not value.int
        for value in (evidence.project, evidence.revision, frame.identity)
    ):
        raise HandoffError("INVALID_IDENTITY")
    if (evidence.project, evidence.revision) != (expected.project, expected.revision):
        raise HandoffError("REVISION_BINDING_MISMATCH")
    anchor = frame.projected_anchor
    if anchor is None or len(anchor) != 2 or not all(isfinite(value) for value in anchor):
        raise HandoffError("INVALID_ANCHOR")
    if (frame.identity, anchor) != (expected.frame.identity, expected.frame.projected_anchor):
        raise HandoffError("FRAME_BINDING_MISMATCH")
    crs = (frame.source_crs, frame.calculation_crs)
    if crs != FIXTURE_CRS or crs != (expected.frame.source_crs, expected.frame.calculation_crs):
        raise HandoffError("CRS_UNSUPPORTED")
    if not frame.provenance or frame.provenance != expected.frame.provenance:
        raise HandoffError("CRS_PROVENANCE_MISMATCH")
    if split_lineage is not None:
        raise HandoffError("SPLIT_LINEAGE_UNSUPPORTED")
    if max(len(source), len(projected)) - 1 > MAX_EXTERIOR_EDGES:
        raise HandoffError("PARCEL_COMPLEXITY_UNSUPPORTED")

    local = tuple(frame.local(projected))
    try:
        parcel(evidence, local, ())
    except ParcelError as error:
        raise HandoffError(str(error)) from error
    except ValidationError as error:
        raise HandoffError("INVALID_PARCEL_INPUT") from error

    try:
        normalized = normalize_land_crs(source, *crs).metric_geometry.exterior
        transformer = Transformer.from_crs(*crs, always_xy=True, allow_ballpark=False, only_best=True)
        ordered = tuple(transformer.transform(*vertex, errcheck=True) for vertex in source)
    except (LandGeometryError, ProjError) as error:
        raise HandoffError("CRS_GEOMETRY_INVALID") from error
    if transformer.definition != frame.provenance:
        raise HandoffError("CRS_PROVENANCE_MISMATCH")
    if ordered != projected:
        raise HandoffError("PROJECTED_COORDINATES_MISMATCH")

    try:
        source_ids = edge_order(local, registry)
        normalized_ids = edge_order(frame.local(normalized), registry)
    except ValueError as error:
        raise HandoffError("EDGE_EVIDENCE_INVALID") from error
    try:
        observed_digest = digest(geometry_vector(frame, local, (), source_ids))
    except ValueError as error:
        raise HandoffError("CANONICAL_GEOMETRY_UNSUPPORTED") from error
    if observed_digest != claimed_digest:
        raise HandoffError("GEOMETRY_DIGEST_MISMATCH")
    return CheckedHandoff(local, source_ids, normalized_ids, observed_digest)
