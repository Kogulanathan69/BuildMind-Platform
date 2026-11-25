"""The twelve isolated synthetic JC-01 designs."""

import json
import os
import subprocess
from dataclasses import replace
from math import cos, radians, sin, sqrt, tan
from pathlib import Path
from uuid import UUID

import pytest
from shapely.geometry import Point

from app.geometry.footprint.parcel import MAX_COORDINATE_M, ParcelError
from app.geometry.land.crs import normalize_land_crs
from jc01_support import (
    Binding, Evidence, Frame, candidate, canonical_bytes, digest, edge_order,
    geometry_vector, parcel, segments, split_evidence,
)

VECTORS_PATH = Path(__file__).parent / "jc01-vectors.json"
VECTORS = json.loads(VECTORS_PATH.read_text(encoding="utf-8"))
FRAME = Frame(UUID(int=50), "EPSG:4326", "EPSG:32644", (500000, 1050000), "synthetic-m2-run")
BINDING = Binding(UUID(int=51), UUID(int=52), FRAME)
SHELL = [(0, 0), (40, 0), (40, 30), (0, 30), (0, 0)]
HOLE = [(10, 10), (12, 10), (12, 12), (10, 12), (10, 10)]
REGISTRY = tuple(zip((UUID(int=i) for i in range(1, 5)), segments(SHELL)))
DISTANCES = dict(zip((key for key, _ in REGISTRY), (1.0, 2.0, 3.0, 4.0)))


def forward_reference(longitude, latitude):
    """Independent WGS84 transverse Mercator series near the zone 44 meridian."""
    a = 6378137
    f = 1 / 298.257223563
    e2 = f * (2 - f)
    phi = radians(latitude)
    offset = radians(longitude - 81) * cos(phi)
    nu = a / sqrt(1 - e2 * sin(phi) ** 2)
    t = tan(phi) ** 2
    c = e2 / (1 - e2) * cos(phi) ** 2
    meridian = a * (
        (1 - e2 / 4 - 3 * e2**2 / 64 - 5 * e2**3 / 256) * phi
        - (3 * e2 / 8 + 3 * e2**2 / 32 + 45 * e2**3 / 1024) * sin(2 * phi)
        + (15 * e2**2 / 256 + 45 * e2**3 / 1024) * sin(4 * phi)
        - 35 * e2**3 / 3072 * sin(6 * phi)
    )
    east = 500000 + 0.9996 * nu * (offset + (1 - t + c) * offset**3 / 6)
    north = 0.9996 * (meridian + nu * tan(phi) * (offset**2 / 2 +
                        (5 - t + 9 * c + 4 * c**2) * offset**4 / 24))
    return east, north


@pytest.fixture(scope="module")
def projected():
    shell = ((81.0, 9.6), (81.0004, 9.6), (81.0004, 9.6003), (81.0, 9.6003), (81.0, 9.6))
    hole = ((81.0001, 9.6001), (81.0002, 9.6001), (81.0002, 9.6002),
            (81.0001, 9.6002), (81.0001, 9.6001))
    return shell, hole, normalize_land_crs(shell, FRAME.source_crs, FRAME.calculation_crs, (hole,))


def evidence_for(binding, shell=SHELL, holes=(HOLE,), registry=REGISTRY, distances=DISTANCES):
    vector = geometry_vector(binding.frame, shell, holes, edge_order(shell, registry))
    return Evidence(binding, digest(vector), distances)


def test_jc01_01(projected):
    from pyproj import Transformer

    shell, hole, result = projected
    inverse_transform = Transformer.from_crs(FRAME.calculation_crs, FRAME.source_crs, always_xy=True)
    inverse_reference_error = 0.0
    assert (result.source_exterior, result.source_holes) == (shell, (hole,))
    forward_error = inverse_error = 0.0
    for source, metric, inverse in zip(
        (shell, hole), (result.metric_geometry.exterior, *result.metric_geometry.holes),
        result.geojson["coordinates"],
    ):
        reference = [forward_reference(*point) for point in source[:-1]]
        expected = sorted(reference)
        inverse_reference_error = max(inverse_reference_error, *(
            abs(a - b) for point, metric_point in zip(source[:-1], reference)
            for a, b in zip(point, inverse_transform.transform(*metric_point, errcheck=True))
        ))
        forward_error = max(forward_error, *(abs(a - b) for p, q in
                            zip(sorted(metric[:-1]), expected) for a, b in zip(p, q)))
        inverse_error = max(inverse_error, *(abs(a - b) for p, q in
                            zip(sorted(map(tuple, inverse[:-1])), sorted(source[:-1])) for a, b in zip(p, q)))
    print(f"reference first point {forward_reference(*shell[0])}")
    print(f"forward max component error {forward_error!r} m; inverse max {inverse_error!r} deg")
    print(f"inverse of independent projected reference max {inverse_reference_error!r} deg")
    assert inverse_reference_error < 1e-10
    assert forward_error < 1e-5
    assert inverse_error < 1e-10


def test_jc01_02(projected):
    _, _, result = projected
    east, north = FRAME.projected_anchor
    assert east and north
    rings = (result.metric_geometry.exterior, *result.metric_geometry.holes)
    locals_ = [FRAME.local(ring) for ring in rings]
    for original, local in zip(rings, locals_):
        assert [(x + east, y + north) for x, y in local] == list(original)
    validated = parcel(BINDING, locals_[0], locals_[1:])
    assert validated.land.coordinateSystem.origin.model_dump() == {"x": 0, "y": 0}
    assert len(validated.polygon.interiors) == 1
    registry = tuple(zip(DISTANCES, segments(locals_[0])))
    evidence = evidence_for(BINDING, locals_[0], locals_[1:], registry)
    result = candidate(BINDING, BINDING, locals_[0], locals_[1:], registry, evidence)
    print(f"projected fixture buildable area {result.candidate.area!r} m^2")
    assert 0 < result.candidate.area < validated.polygon.area


def test_jc01_03():
    limit = MAX_COORDINATE_M
    assert FRAME.projected_anchor[1] > limit
    assert parcel(BINDING, SHELL, [HOLE]).polygon.is_valid
    boundary = [(limit - 2, 0), (limit, 0), (limit, 2), (limit - 2, 2), (limit - 2, 0)]
    assert parcel(BINDING, boundary, []).polygon.area == 4
    with pytest.raises(ParcelError, match="PARCEL_PRECISION_UNSUPPORTED"):
        parcel(BINDING, [(x + 0.01, y) for x, y in boundary], [])


def test_jc01_04():
    evidence = evidence_for(BINDING)
    forward = candidate(BINDING, BINDING, SHELL, [HOLE], REGISTRY, evidence)
    reverse = candidate(BINDING, BINDING, SHELL[::-1], [HOLE[::-1]], REGISTRY, evidence)
    assert edge_order(SHELL[::-1], REGISTRY) == tuple(reversed(tuple(DISTANCES)))
    assert forward.candidate.symmetric_difference(reverse.candidate).area < 1e-8
    assert all(forward.candidate.distance(edge) >= DISTANCES[key]
               for edge, key in zip(parcel(BINDING, SHELL, [HOLE]).edges, DISTANCES))


def test_jc01_05():
    rotated = SHELL[1:] + [SHELL[1]]
    assert edge_order(rotated, REGISTRY) == tuple(DISTANCES)[1:] + tuple(DISTANCES)[:1]
    assert evidence_for(BINDING, rotated).geometry_digest == evidence_for(BINDING).geometry_digest
    assert digest(VECTORS[0]) == digest(VECTORS[1])


@pytest.fixture
def split():
    new_shell = SHELL[:1] + [(20, 0)] + SHELL[1:]
    child_ids = (UUID(int=8), UUID(int=9))
    children = tuple(zip(child_ids, segments(new_shell)[:2]))
    return new_shell, children


def test_jc01_06(split):
    shell, children = split
    updated = split_evidence(REGISTRY[0], children, DISTANCES, policy="synthetic-copy-parent")
    registry = children + REGISTRY[1:]
    revised = replace(BINDING, revision=UUID(int=53))
    evidence = evidence_for(revised, shell, registry=registry, distances=updated)
    assert [updated[key] for key, _ in children] == [1.0, 1.0]
    assert REGISTRY[0][0] not in updated
    assert candidate(revised, revised, shell, [HOLE], registry, evidence).candidate.area > 0


def test_jc01_07(split):
    shell, children = split
    with pytest.raises(ValueError, match="missing child evidence"):
        split_evidence(REGISTRY[0], children, DISTANCES, policy=None)
    with pytest.raises(ValueError, match="invalid split geometry"):
        split_evidence(REGISTRY[0], (children[0], (children[1][0], ((20, 0), (40, 1)))),
                       DISTANCES, policy="synthetic-copy-parent")
    for endpoints in (((21, 0), (40, 0)), ((19, 0), (40, 0))):
        with pytest.raises(ValueError, match="incomplete or ambiguous split"):
            split_evidence(REGISTRY[0], (children[0], (children[1][0], endpoints)),
                           DISTANCES, policy="synthetic-copy-parent")
    registry = children + REGISTRY[1:]
    evidence = evidence_for(BINDING, shell, registry=registry)
    with pytest.raises(ValueError, match="stale or mismatched"):
        candidate(BINDING, BINDING, shell, [HOLE], registry, evidence)


def test_jc01_08():
    with pytest.raises(ValueError, match="registry mismatch"):
        edge_order(SHELL, REGISTRY[:-1])
    with pytest.raises(ValueError, match="duplicate or nil"):
        edge_order(SHELL, REGISTRY[:-1] + ((REGISTRY[0][0], REGISTRY[-1][1]),))
    with pytest.raises(ValueError, match="ambiguous physical edge"):
        edge_order(SHELL, REGISTRY + ((UUID(int=99), REGISTRY[-1][1]),))


def test_jc01_09():
    evidence = evidence_for(BINDING)
    for current in (
        replace(BINDING, project=UUID(int=99)),
        replace(BINDING, revision=UUID(int=99)),
        replace(BINDING, frame=replace(FRAME, identity=UUID(int=99))),
        replace(BINDING, frame=replace(FRAME, projected_anchor=(500001, 1050000))),
    ):
        with pytest.raises(ValueError, match="stale or mismatched"):
            candidate(current, current, SHELL, [HOLE], REGISTRY, evidence)
    with pytest.raises(ValueError, match="stale or mismatched"):
        candidate(BINDING, BINDING, SHELL, [HOLE], REGISTRY,
                  replace(evidence, geometry_digest="0" * 64))


def test_jc01_10():
    evidence = evidence_for(BINDING)
    empty = replace(BINDING, frame=replace(FRAME, provenance=""))
    for current, confirmation in (
        (empty, empty), (BINDING, None),
        (BINDING, replace(BINDING, revision=UUID(int=99))),
    ):
        with pytest.raises(ValueError, match="provenance or confirmation"):
            candidate(current, confirmation, SHELL, [HOLE], REGISTRY, evidence)


def test_jc01_11():
    with pytest.raises(ParcelError, match="POLYGON_INVALID"):
        parcel(BINDING, [SHELL[i] for i in (0, 2, 1, 3, 0)], [])
    outside = [(x + 40, y) for x, y in HOLE]
    with pytest.raises(ParcelError, match="POLYGON_INVALID"):
        parcel(BINDING, SHELL, [outside])
    with pytest.raises(ParcelError, match="PARCEL_PRECISION_UNSUPPORTED"):
        parcel(BINDING, SHELL[:1] + [(0.0000009, 0)] + SHELL[1:], [])
    assert parcel(BINDING, SHELL[:1] + [(0.000001, 0)] + SHELL[1:], []).polygon.is_valid
    footprint = candidate(BINDING, BINDING, SHELL, [HOLE], REGISTRY, evidence_for(BINDING))
    assert footprint.candidate.contains(Point(8, 8))
    assert not footprint.candidate.covers(Point(11, 11))
    assert not footprint.candidate.covers(Point(0.5, 8))
    collapsed = [list(row) for row in VECTORS[0]["exterior"]]
    collapsed[1][:2] = ["0.0004", "0"]
    with pytest.raises(ValueError, match="collapsed quantized ring"):
        digest(VECTORS[0] | {"exterior": collapsed})


def test_jc01_12():
    import base64

    assembly = os.environ.get("JC01_PARITY_DLL")
    if not assembly:
        pytest.fail("JC01_PARITY_DLL is required for real C# parity")
    result = subprocess.run(
        ["dotnet", assembly, str(VECTORS_PATH)], check=True, capture_output=True, text=True,
        timeout=30,
    )
    expected = [
        f"{base64.b64encode(canonical_bytes(vector)).decode('ascii')} {digest(vector)}"
        for vector in VECTORS
    ]
    assert result.stdout.splitlines() == expected
    print(result.stdout, end="")
    assert expected[0] == expected[1]
    assert len(set(expected)) == 3
    assert b"500000000,1000000000\n0,0," in canonical_bytes(VECTORS[0])
    assert b"40002,0," in canonical_bytes(VECTORS[0])
