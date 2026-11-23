import math

import pytest

from app.geometry.land.crs import normalize_land_crs


def test_real_pyproj_transforms_wgs84_to_utm_and_back():
    pytest.importorskip("pyproj")

    source_ring = [
        [79.8, 9.6],
        [79.8, 9.61],
        [79.81, 9.61],
        [79.81, 9.6],
        [79.8, 9.6],
    ]

    result = normalize_land_crs(
        source_ring,
        source_crs="EPSG:4326",
        calculation_crs="EPSG:32644",
    )

    assert result.source_crs == "EPSG:4326"
    assert result.calculation_crs == "EPSG:32644"
    assert result.geometry_crs == "EPSG:4326"
    assert result.metric_geometry.area_m2 > 0
    assert result.metric_geometry.perimeter_m > 0
    assert math.isfinite(result.metric_geometry.area_m2)
    assert math.isfinite(result.metric_geometry.perimeter_m)

    for x, y in result.metric_geometry.exterior:
        assert 100_000 < x < 900_000
        assert 0 < y < 10_000_000

    returned_ring = result.geojson["coordinates"][0]
    longitudes = [point[0] for point in returned_ring]
    latitudes = [point[1] for point in returned_ring]

    assert min(longitudes) == pytest.approx(79.8, abs=1e-7)
    assert max(longitudes) == pytest.approx(79.81, abs=1e-7)
    assert min(latitudes) == pytest.approx(9.6, abs=1e-7)
    assert max(latitudes) == pytest.approx(9.61, abs=1e-7)
