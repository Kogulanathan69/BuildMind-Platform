"""Synthetic JC-01 test support. No shared contract or regulatory authority."""

from dataclasses import dataclass
from decimal import Decimal, ROUND_HALF_EVEN
from hashlib import sha256
from math import isfinite
from uuid import UUID

from shapely.geometry import LineString

from app.geometry.footprint.parcel import ConfirmedMetricParcel, validate_confirmed_parcel
from app.geometry.footprint.setbacks import build_footprint

PROFILE = "jc01-geometry-experiment/1"


def segment(a, b):
    return tuple(sorted((tuple(a), tuple(b))))


def segments(ring):
    return tuple(segment(a, b) for a, b in zip(ring, ring[1:]))


def edge_order(ring, registry):
    ids = [UUID(str(edge_id)) for edge_id, _ in registry]
    keys = [key for _, key in registry]
    if any(not edge_id.int for edge_id in ids) or len(set(ids)) != len(ids):
        raise ValueError("duplicate or nil edge UUID")
    if len(set(keys)) != len(keys):
        raise ValueError("ambiguous physical edge")
    lookup = dict(zip(keys, ids))
    expected = segments(ring)
    if len(set(expected)) != len(expected) or set(expected) != set(lookup):
        raise ValueError("edge registry mismatch")
    return tuple(lookup[key] for key in expected)


def split_evidence(parent, children, distances, *, policy):
    """A direct, complete partition of one synthetic segment with fresh IDs."""
    parent_id, parent_segment = parent
    child_ids = {edge_id for edge_id, _ in children}
    if (
        len(children) < 2 or len(child_ids) != len(children)
        or child_ids & distances.keys() or any(not edge_id.int for edge_id in child_ids)
        or parent_id not in distances
    ):
        raise ValueError("invalid split identity")
    line = LineString(parent_segment)
    pieces = [LineString(key) for _, key in children]
    if any(not piece.length or not line.covers(piece) for piece in pieces):
        raise ValueError("invalid split geometry")
    intervals = sorted(
        sorted(line.project(point) for point in piece.boundary.geoms) for piece in pieces
    )
    if (
        intervals[0][0] != 0 or intervals[-1][1] != line.length
        or any(left[1] != right[0] for left, right in zip(intervals, intervals[1:]))
    ):
        raise ValueError("incomplete or ambiguous split")
    if policy != "synthetic-copy-parent":
        raise ValueError("missing child evidence")
    return {key: value for key, value in distances.items() if key != parent_id} | {
        key: distances[parent_id] for key in child_ids
    }


@dataclass(frozen=True)
class Frame:
    identity: UUID
    source_crs: str
    calculation_crs: str
    projected_anchor: tuple[float, float]
    provenance: str

    def local(self, ring):
        east, north = self.projected_anchor
        return [(x - east, y - north) for x, y in ring]


@dataclass(frozen=True)
class Binding:
    project: UUID
    revision: UUID
    frame: Frame


@dataclass(frozen=True)
class Evidence:
    binding: Binding
    geometry_digest: str
    distances: dict[UUID, float]


def candidate(binding, confirmation, shell, holes, registry, evidence):
    if not binding.frame.provenance or confirmation != binding:
        raise ValueError("missing transformation provenance or confirmation")
    ids = edge_order(shell, registry)
    vector = geometry_vector(binding.frame, shell, holes, ids)
    if (
        evidence.binding != binding or evidence.geometry_digest != digest(vector)
        or set(ids) != set(evidence.distances)
        or any(not isfinite(value) or value < 0 for value in evidence.distances.values())
    ):
        raise ValueError("stale or mismatched setback evidence")
    return build_footprint(parcel(binding, shell, holes), tuple(evidence.distances[key] for key in ids))


def geometry_vector(frame, shell, holes, ids):
    return {
        "frameId": str(frame.identity),
        "source": frame.source_crs,
        "calculation": frame.calculation_crs,
        "anchor": [str(value) for value in frame.projected_anchor],
        "exterior": [[str(x), str(y), str(edge_id)] for (x, y), edge_id in zip(shell, ids)],
        "holes": [[[str(x), str(y)] for x, y in ring[:-1]] for ring in holes],
    }


def parcel(binding, shell, holes):
    def points(ring):
        return [{"x": x, "y": y} for x, y in ring]

    snapshot = ConfirmedMetricParcel(
        projectId=binding.project, landRevisionId=binding.revision,
        land={
            "schemaVersion": "metric-land/0.1-draft",
            "coordinateSystem": {
                "type": "localCartesian", "unit": "m", "origin": {"x": 0, "y": 0},
                "xDirection": "right", "yDirection": "up",
            },
            "boundary": {"exterior": points(shell), "holes": [points(ring) for ring in holes]},
        },
    )
    return validate_confirmed_parcel(snapshot, binding.project, binding.revision)


def grid(value):
    return int((Decimal(value) * 1000).to_integral_value(rounding=ROUND_HALF_EVEN))


def canonical_ring(ring, exterior):
    points = [(grid(row[0]), grid(row[1])) for row in ring]
    ids = [str(UUID(row[2])) for row in ring] if exterior else [""] * len(points)
    if len(points) < 3 or len(set(points)) != len(points):
        raise ValueError("collapsed quantized ring")
    area = sum(x * next_y - y * next_x for (x, y), (next_x, next_y) in
               zip(points, points[1:] + points[:1]))
    if not area:
        raise ValueError("zero quantized area")
    if (area > 0) != exterior:
        points.reverse()
        ids = ids[-2::-1] + ids[-1:]
    start = points.index(min(points))
    rows = list(zip(points, ids))
    return ";".join(
        f"{x},{y},{edge_id}" if exterior else f"{x},{y}"
        for (x, y), edge_id in rows[start:] + rows[:start]
    )


def canonical_bytes(vector):
    return ("\n".join([
        PROFILE, str(UUID(vector["frameId"])), vector["source"], vector["calculation"],
        ",".join(str(grid(value)) for value in vector["anchor"]),
        canonical_ring(vector["exterior"], True),
        *sorted(canonical_ring(ring, False) for ring in vector["holes"]),
    ]) + "\n").encode("ascii")


def digest(vector):
    return sha256(canonical_bytes(vector)).hexdigest()
