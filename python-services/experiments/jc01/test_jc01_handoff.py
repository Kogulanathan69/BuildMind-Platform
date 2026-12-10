"""M6 experimental handoff checks using the exact published synthetic M2 ring."""

from dataclasses import replace
from math import cos, pi, sin
from uuid import UUID

import pytest

from jc01_handoff import HandoffError, validate_handoff
from jc01_support import Binding, Frame, segments

SOURCE = ((79.8, 9.6), (79.8, 9.61), (79.81, 9.61), (79.81, 9.6), (79.8, 9.6))
PROJECTED = (
    (368318.5817234892, 1061417.5993328472),
    (368322.4467667083, 1062523.439434728),
    (369419.9103523682, 1062519.6176857483),
    (369416.0775405904, 1061413.7814112825),
    (368318.5817234892, 1061417.5993328472),
)
FRAME = Frame(
    UUID(int=50), "EPSG:4326", "EPSG:32644", PROJECTED[0],
    "proj=pipeline step proj=unitconvert xy_in=deg xy_out=rad step proj=utm zone=44 ellps=WGS84",
)
BINDING = Binding(UUID(int=51), UUID(int=52), FRAME)
IDS = tuple(UUID(int=value) for value in range(1, 5))
REGISTRY = tuple(zip(IDS, segments(FRAME.local(PROJECTED))))
DIGEST = "268f6b931336fcc720b59e39935ea6de32dbc1d090bb911a382d19c6ffd107c7"


def check(evidence=BINDING, source=SOURCE, projected=PROJECTED, registry=REGISTRY, claim=DIGEST, **kwargs):
    return validate_handoff(BINDING, evidence, source, projected, registry, claim, **kwargs)


def test_exact_m2_handoff_with_fixed_anchor():
    result = check()
    assert result.local_exterior == (
        (0.0, 0.0),
        (3.8650432190624997, 1105.8401018807199),
        (1101.3286288789823, 1102.0183529010974),
        (1097.4958171012113, -3.8179215646814555),
        (0.0, 0.0),
    )
    assert result.source_edge_ids == IDS
    assert result.normalized_edge_ids == IDS[::-1]
    assert result.geometry_digest == DIGEST


@pytest.mark.parametrize("reverse", [False, True])
@pytest.mark.parametrize("offset", range(4))
def test_reversal_rotation_and_stable_physical_edges(reverse, offset):
    order = list(range(4))
    if reverse:
        order.reverse()
    order = order[offset:] + order[:offset]
    edge_indices = [
        (index - 1) % 4 if reverse else index for index in order
    ]
    closed_order = order + order[:1]
    result = check(
        source=tuple(SOURCE[index] for index in closed_order),
        projected=tuple(PROJECTED[index] for index in closed_order),
    )
    assert result.source_edge_ids == tuple(IDS[index] for index in edge_indices)
    start = order[0]
    assert result.normalized_edge_ids == tuple(IDS[(start - step) % 4] for step in range(1, 5))
    assert result.geometry_digest == DIGEST


@pytest.mark.parametrize(
    ("evidence", "code"),
    [
        (replace(BINDING, frame=replace(FRAME, projected_anchor=None)), "INVALID_ANCHOR"),
        (replace(BINDING, frame=replace(FRAME, projected_anchor=PROJECTED[1])), "FRAME_BINDING_MISMATCH"),
        (replace(BINDING, frame=replace(FRAME, identity=UUID(int=99))), "FRAME_BINDING_MISMATCH"),
        (replace(BINDING, revision=UUID(int=99)), "REVISION_BINDING_MISMATCH"),
        (replace(BINDING, project=UUID(int=99)), "REVISION_BINDING_MISMATCH"),
        (replace(BINDING, project=UUID(int=0)), "INVALID_IDENTITY"),
        (replace(BINDING, frame=replace(FRAME, provenance="")), "CRS_PROVENANCE_MISMATCH"),
        (replace(BINDING, frame=replace(FRAME, provenance="unrelated operation")), "CRS_PROVENANCE_MISMATCH"),
        (replace(BINDING, frame=replace(FRAME, source_crs="EPSG:3857")), "CRS_UNSUPPORTED"),
        (replace(BINDING, frame=replace(FRAME, calculation_crs="EPSG:32643")), "CRS_UNSUPPORTED"),
    ],
)
def test_binding_and_provenance_fail_closed(evidence, code):
    with pytest.raises(HandoffError, match=f"^{code}$"):
        check(evidence=evidence)


@pytest.mark.parametrize(
    "registry",
    [
        REGISTRY[:-1],
        REGISTRY[:-1] + ((UUID(int=0), REGISTRY[-1][1]),),
        REGISTRY[:-1] + ((IDS[0], REGISTRY[-1][1]),),
        REGISTRY + ((UUID(int=99), REGISTRY[0][1]),),
    ],
    ids=["missing", "nil", "duplicate-uuid", "ambiguous-segment"],
)
def test_invalid_edge_registry(registry):
    with pytest.raises(HandoffError, match="^EDGE_EVIDENCE_INVALID$"):
        check(registry=registry)


def test_exterior_complexity_limit():
    ring = tuple((cos(i * 2 * pi / 129), sin(i * 2 * pi / 129)) for i in range(129))
    with pytest.raises(HandoffError, match="^PARCEL_COMPLEXITY_UNSUPPORTED$"):
        check(projected=ring + ring[:1])


def test_local_coordinate_magnitude_limit():
    outside = (PROJECTED[1][0], PROJECTED[1][1] + 1_000_001)
    with pytest.raises(HandoffError, match="^PARCEL_PRECISION_UNSUPPORTED$"):
        check(projected=(PROJECTED[0], outside, *PROJECTED[2:]))


def test_self_intersection():
    with pytest.raises(HandoffError, match="^POLYGON_INVALID$"):
        check(projected=tuple(PROJECTED[i] for i in (0, 2, 1, 3, 0)))


def test_exact_projected_coordinate_mismatch():
    east, north = PROJECTED[1]
    with pytest.raises(HandoffError, match="^PROJECTED_COORDINATES_MISMATCH$"):
        check(projected=(PROJECTED[0], (east + 0.01, north), *PROJECTED[2:]))


def test_digest_mismatch():
    with pytest.raises(HandoffError, match="^GEOMETRY_DIGEST_MISMATCH$"):
        check(claim="0" * 64)


def test_split_lineage_rejected_without_inheriting_evidence():
    with pytest.raises(HandoffError, match="^SPLIT_LINEAGE_UNSUPPORTED$"):
        check(split_lineage={"parent": IDS[0], "children": (UUID(int=90), UUID(int=91))})
