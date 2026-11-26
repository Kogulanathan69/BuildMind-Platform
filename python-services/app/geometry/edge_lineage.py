"""Validation of caller-supplied source-edge lineage.

Identity is never derived from coordinate equality.  The caller must supply a
stable non-empty edge ID for every edge in both revisions.
"""

from dataclasses import dataclass
from enum import StrEnum
from math import isfinite


@dataclass(frozen=True)
class SourceEdge:
    edge_id: str
    start: tuple[float, float]
    end: tuple[float, float]


@dataclass(frozen=True)
class EdgeRing:
    frame_id: str
    edges: tuple[SourceEdge, ...]


class LineageStatus(StrEnum):
    PRESERVED = "PRESERVED"
    PRESERVED_REVERSED = "PRESERVED_REVERSED"
    INVALID = "INVALID"
    FRAME_MISMATCH = "FRAME_MISMATCH"
    AMBIGUOUS = "AMBIGUOUS"


@dataclass(frozen=True)
class LineageResult:
    status: LineageStatus
    code: str


def _valid_point(point: object) -> bool:
    if not isinstance(point, tuple) or len(point) != 2:
        return False
    try:
        return all(
            not isinstance(value, bool)
            and isinstance(value, (int, float))
            and isfinite(value)
            for value in point
        )
    except (OverflowError, ValueError, TypeError):
        return False


def _validate(ring: EdgeRing) -> str | None:
    if not ring.frame_id:
        return "FRAME_ID_REQUIRED"
    if len(ring.edges) < 3:
        return "EDGE_RING_TOO_SHORT"
    identifiers = [edge.edge_id for edge in ring.edges]
    if any(not isinstance(value, str) or not value.strip() for value in identifiers):
        return "SOURCE_EDGE_ID_REQUIRED"
    if len(set(identifiers)) != len(identifiers):
        return "DUPLICATE_SOURCE_EDGE_ID"
    for index, edge in enumerate(ring.edges):
        if not _valid_point(edge.start) or not _valid_point(edge.end) or edge.start == edge.end:
            return "EDGE_GEOMETRY_INVALID"
        if edge.end != ring.edges[(index + 1) % len(ring.edges)].start:
            return "EDGE_RING_NOT_CONTIGUOUS"
    return None


def _is_rotation(candidate: list[str], expected: list[str]) -> bool:
    return len(candidate) == len(expected) and any(
        candidate == expected[offset:] + expected[:offset] for offset in range(len(expected))
    )


def compare_edge_lineage(source: EdgeRing, candidate: EdgeRing) -> LineageResult:
    source_error = _validate(source)
    if source_error:
        return LineageResult(LineageStatus.INVALID, source_error)
    candidate_error = _validate(candidate)
    if candidate_error:
        return LineageResult(LineageStatus.INVALID, candidate_error)
    if source.frame_id != candidate.frame_id:
        return LineageResult(LineageStatus.FRAME_MISMATCH, "COORDINATE_FRAME_MISMATCH")
    source_ids = [edge.edge_id for edge in source.edges]
    candidate_ids = [edge.edge_id for edge in candidate.edges]
    if set(source_ids) != set(candidate_ids) or len(source_ids) != len(candidate_ids):
        return LineageResult(LineageStatus.AMBIGUOUS, "EDGE_SPLIT_MERGE_LINEAGE_REQUIRED")
    if _is_rotation(candidate_ids, source_ids):
        return LineageResult(LineageStatus.PRESERVED, "EDGE_LINEAGE_PRESERVED")
    if _is_rotation(candidate_ids, list(reversed(source_ids))):
        return LineageResult(LineageStatus.PRESERVED_REVERSED, "EDGE_LINEAGE_PRESERVED_REVERSED")
    return LineageResult(LineageStatus.AMBIGUOUS, "EDGE_ORDER_LINEAGE_AMBIGUOUS")
