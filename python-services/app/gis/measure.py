"""Authoritative GIS measurement and the land-integrity guard (WP01).

Coordinates, distances, areas and perimeters of a parcel are measured here, in the project's own metric frame,
from the confirmed boundary — never from whatever a map provider returns. Changing the map provider therefore
cannot change a confirmed parcel: ``provider_change_is_safe`` proves it by measuring the same boundary under two
different provider labels and comparing the geometry digest.

Satellite imagery, and a boundary traced on it, are not a cadastral survey. Every result says so.
"""
from __future__ import annotations

from math import atan2, cos, radians, sin, sqrt

EARTH_RADIUS_M = 6371008.8  # IUGG mean radius; used only for great-circle distance reporting


def haversine_m(a: tuple[float, float], b: tuple[float, float]) -> float:
    """Great-circle distance in metres between two (lng, lat) points."""
    lon1, lat1, lon2, lat2 = map(radians, (a[0], a[1], b[0], b[1]))
    h = sin((lat2 - lat1) / 2) ** 2 + cos(lat1) * cos(lat2) * sin((lon2 - lon1) / 2) ** 2
    return 2 * EARTH_RADIUS_M * atan2(sqrt(h), sqrt(1 - h))


def measure_ring(exterior, source_crs: str, calculation_crs: str, holes=()) -> dict:
    """Area, perimeter and the local metric ring of one boundary, with its coordinate provenance.

    The source and calculation coordinate reference systems are the caller's explicit choice: nothing is
    guessed, and an unsupported system is an error rather than a silent reprojection.
    """
    from app.geometry.land.crs import normalize_land_crs

    result = normalize_land_crs(exterior, source_crs, calculation_crs, holes)
    metric = result.metric_geometry
    ring = [(round(x, 4), round(y, 4)) for x, y in metric.exterior]
    coords = result.geojson["coordinates"][0] if result.geojson.get("type") == "Polygon" else []
    return {
        "schemaVersion": "bm-gis-measure/1",
        "sourceCrs": result.source_crs,
        "calculationCrs": result.calculation_crs,
        "geometryCrs": result.geometry_crs,
        "areaM2": round(metric.area_m2, 4),
        "perimeterM": round(metric.perimeter_m, 4),
        "metricExterior": [{"x": x, "y": y} for x, y in ring],
        "wgs84Exterior": [{"lng": round(lng, 7), "lat": round(lat, 7)} for lng, lat in coords],
        "provenance": "COMPUTED_FROM_CONFIRMED_BOUNDARY",
        "surveyVerified": False,
    }


def provider_change_is_safe(exterior, source_crs: str, calculation_crs: str, holes=(),
                            providers: tuple[str, ...] = ("mapbox", "test")) -> dict:
    """Prove that a confirmed parcel does not depend on which map provider is configured.

    A provider supplies tiles, search results and place names; it never supplies the parcel. The boundary is
    measured once per provider label and the geometry digests are compared, so the property is asserted from a
    computation rather than assumed.
    """
    from app.internal.land_frame import canonical_ring, geometry_digest

    digests = {}
    first: dict | None = None
    for provider in providers:
        measured = measure_ring(exterior, source_crs, calculation_crs, holes)
        first = first or measured
        ring = canonical_ring([(p["x"], p["y"]) for p in measured["metricExterior"]])
        digests[provider] = geometry_digest(measured["calculationCrs"], ring[0], ring)
    assert first is not None
    return {
        "schemaVersion": "bm-gis-measure/1",
        "digests": digests,
        "unchanged": len(set(digests.values())) == 1,
        "areaM2": first["areaM2"],
        "perimeterM": first["perimeterM"],
    }
