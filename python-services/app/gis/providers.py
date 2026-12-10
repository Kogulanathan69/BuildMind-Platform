"""Provider-independent GIS capability reporting (WP01).

The browser renders the map, so the providers themselves live in the Angular application. This module is the
server's authoritative statement of *which* providers a deployment may use and what each one is allowed to do,
so a client cannot enable a provider the deployment has not authorised, and an operator can read the hold.

Google Maps is ON HOLD: it is listed so the hold is visible and auditable, with no credential and no capability.
"""
from __future__ import annotations

CAPABILITIES = ("addressSearch", "forwardGeocode", "reverseGeocode", "mapRendering",
                "satelliteImagery", "boundaryDrawing")

PROVIDERS: dict[str, dict] = {
    "none": {"label": "No map provider", "availability": "NOT_CONFIGURED", "capabilities": ()},
    "mapbox": {
        "label": "Mapbox",
        "availability": "READY",
        "capabilities": CAPABILITIES,
        "note": "Public, URL-restricted token only; requests never carry a BuildMind session.",
    },
    "test": {
        "label": "Test provider (demo data)",
        "availability": "READY",
        "capabilities": ("addressSearch", "forwardGeocode", "reverseGeocode", "boundaryDrawing"),
        "note": "Deterministic offline places; renders no imagery and makes no billed request.",
    },
    "google": {
        "label": "Google Maps (on hold)",
        "availability": "ON_HOLD",
        "capabilities": (),
        "note": "Google Maps is on hold for BuildMind: not activated, no credential issued, nothing billed.",
    },
}


def capabilities(configured: str | None) -> dict:
    """What the deployment's configured provider may do, and what every known provider would offer.

    An unknown provider name is reported as unknown rather than quietly falling back to a working one.
    """
    name = (configured or "none").strip().lower()
    known = name in PROVIDERS
    selected = PROVIDERS.get(name, {"label": name or "unknown", "availability": "UNAVAILABLE", "capabilities": ()})
    return {
        "schemaVersion": "bm-gis-capabilities/1",
        "provider": name if known else "unknown",
        "configuredName": configured,
        "label": selected["label"],
        "availability": selected["availability"] if known else "UNAVAILABLE",
        "capabilities": sorted(selected["capabilities"]),
        "note": selected.get("note"),
        "holds": sorted(k for k, v in PROVIDERS.items() if v["availability"] == "ON_HOLD"),
        "known": sorted(PROVIDERS),
        # Measurement never comes from a provider; it is computed from the confirmed boundary.
        "measurementSource": "CONFIRMED_BOUNDARY",
        "imageryIsNotSurvey": True,
    }
