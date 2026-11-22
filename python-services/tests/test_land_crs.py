import pytest

from app.geometry.land.crs import (
    _normalise_source_ring,
    _validate_geographic_coordinates,
    normalize_land_crs,
)
from app.geometry.land.validation import LandGeometryError


def test_missing_source_crs_is_rejected_before_pyproj_import():
    with pytest.raises(LandGeometryError) as error:
        normalize_land_crs(
            [[0, 0], [10, 0], [10, 10], [0, 10], [0, 0]],
            "",
            "EPSG:32644",
        )

    assert error.value.code == "SOURCE_CRS_REQUIRED"


def test_missing_calculation_crs_is_rejected_before_pyproj_import():
    with pytest.raises(LandGeometryError) as error:
        normalize_land_crs(
            [[0, 0], [10, 0], [10, 10], [0, 10], [0, 0]],
            "EPSG:4326",
            "",
        )

    assert error.value.code == "CALCULATION_CRS_REQUIRED"


def test_unclosed_source_ring_is_rejected():
    with pytest.raises(LandGeometryError) as error:
        _normalise_source_ring([
            [0, 0], [10, 0], [10, 10], [0, 10]
        ])

    assert error.value.code == "SOURCE_RING_NOT_CLOSED"


def test_non_finite_source_coordinate_is_rejected():
    with pytest.raises(LandGeometryError) as error:
        _normalise_source_ring([
            [0, 0], [10, 0], [10, float("nan")],
            [0, 10], [0, 0]
        ])

    assert error.value.code == "NON_FINITE_SOURCE_COORDINATE"


def test_boolean_source_coordinate_is_rejected():
    with pytest.raises(LandGeometryError) as error:
        _normalise_source_ring([
            [0, 0], [True, 0], [10, 10], [0, 10], [0, 0]
        ])

    assert error.value.code == "INVALID_SOURCE_COORDINATE"


def test_invalid_holes_container_is_rejected_before_pyproj_import():
    with pytest.raises(LandGeometryError) as error:
        normalize_land_crs(
            [[0, 0], [10, 0], [10, 10], [0, 10], [0, 0]],
            "EPSG:4326",
            "EPSG:32644",
            holes="invalid",
        )

    assert error.value.code == "INVALID_HOLES"



def test_valid_geographic_coordinates_are_accepted():
    _validate_geographic_coordinates((
        ((79.8, 9.6), (79.9, 9.6), (79.9, 9.7), (79.8, 9.6)),
    ))


def test_longitude_outside_wgs84_range_is_rejected():
    with pytest.raises(LandGeometryError) as error:
        _validate_geographic_coordinates((
            ((181, 9), (179, 9), (179, 10), (181, 9)),
        ))

    assert error.value.code == "SOURCE_LONGITUDE_OUT_OF_RANGE"


def test_latitude_outside_wgs84_range_is_rejected():
    with pytest.raises(LandGeometryError) as error:
        _validate_geographic_coordinates((
            ((79, 91), (80, 91), (80, 90), (79, 91)),
        ))

    assert error.value.code == "SOURCE_LATITUDE_OUT_OF_RANGE"



def test_duplicate_consecutive_source_vertices_are_rejected():
    with pytest.raises(LandGeometryError) as error:
        _normalise_source_ring([
            [0, 0], [10, 0], [10, 0], [10, 10], [0, 0]
        ])

    assert error.value.code == "DUPLICATE_CONSECUTIVE_VERTEX"


def test_source_ring_with_insufficient_distinct_vertices_is_rejected():
    with pytest.raises(LandGeometryError) as error:
        _normalise_source_ring([
            [0, 0], [10, 0], [0, 0], [10, 0], [0, 0]
        ])

    assert error.value.code == "INSUFFICIENT_DISTINCT_VERTICES"


def test_source_ring_point_limit_is_enforced():
    ring = [[float(index), 0] for index in range(10001)]
    ring[-1] = ring[0]

    with pytest.raises(LandGeometryError) as error:
        _normalise_source_ring(ring)

    assert error.value.code == "RING_LIMIT_EXCEEDED"


def test_source_hole_limit_is_enforced_before_pyproj_import():
    with pytest.raises(LandGeometryError) as error:
        normalize_land_crs(
            [[0, 0], [10, 0], [10, 10], [0, 10], [0, 0]],
            "EPSG:4326",
            "EPSG:32644",
            holes=[[] for _ in range(101)],
        )

    assert error.value.code == "HOLE_LIMIT_EXCEEDED"
