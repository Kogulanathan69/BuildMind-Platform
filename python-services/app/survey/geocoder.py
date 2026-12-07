"""Reverse geocoding as a port. Disabled unless explicitly configured; no provider is configured in this product.

What may leave the system: a coordinate pair, never the survey document, its text, or the customer's identity.
What is kept: the outcome of the comparison and the administrative names it used. Latitude/longitude returned by a
provider are not stored (Google allows latitude/longitude caching for 30 days at most; this port does not cache them).
Cost control: an explicit daily call budget, and coordinates outside the service area are never sent.

Live use needs the owner's explicit approval (billing, key restrictions, retention, terms). The class below is the
implementation that approval would activate; tests exercise it only with a canned, injected HTTP function.
"""
import time
from collections.abc import Callable, Mapping
from urllib.parse import urlencode

ENDPOINT = "https://maps.googleapis.com/maps/api/geocode/json"
_LAT = (5.5, 10.2)
_LNG = (79.3, 82.2)
UNAVAILABLE = {"status": "UNAVAILABLE", "source": "google"}


def from_environment(env: Mapping[str, str]) -> "GoogleReverseGeocoder | None":
    """A geocoder only when both the provider and a server-side key were set on purpose. Otherwise there is none."""
    if (env.get("BM_GEOCODING_PROVIDER") or "").strip().lower() != "google":
        return None
    key = (env.get("BM_GEOCODING_API_KEY") or "").strip()
    if not key:
        return None
    budget = int(env.get("BM_GEOCODING_DAILY_BUDGET") or "0")
    if budget <= 0:
        return None
    return GoogleReverseGeocoder(key, _fetch, daily_budget=budget)


def _fetch(url: str) -> dict:  # pragma: no cover - the only network call, reachable only through from_environment
    import json
    from urllib.request import urlopen

    with urlopen(url, timeout=5) as response:  # noqa: S310 - fixed https endpoint
        return json.loads(response.read())


def _component(components: list, *types: str) -> str | None:
    for wanted in types:
        for item in components:
            if wanted in (item.get("types") or []):
                return item.get("long_name")
    return None


def parse_google_reverse(payload: object) -> dict:
    """Administrative names and match precision only. The provider's coordinates and place id are dropped."""
    if not isinstance(payload, dict):
        return dict(UNAVAILABLE)
    status = payload.get("status")
    if status == "ZERO_RESULTS":
        return {"status": "ZERO_RESULTS", "source": "google"}
    results = payload.get("results")
    if status != "OK" or not isinstance(results, list) or not results or not isinstance(results[0], dict):
        return dict(UNAVAILABLE)
    first = results[0]
    components = first.get("address_components") or []
    geometry = first.get("geometry") or {}
    return {
        "status": "OK",
        "district": _component(components, "administrative_area_level_2"),
        "province": _component(components, "administrative_area_level_1"),
        "village": _component(components, "sublocality_level_1", "sublocality", "locality", "neighborhood"),
        "road": _component(components, "route"),
        "locationType": geometry.get("location_type"),
        "source": "google",
    }


class GoogleReverseGeocoder:
    def __init__(self, api_key: str, get_json: Callable[[str], object], *, daily_budget: int,
                 clock: Callable[[], float] = time.time):
        self._key = api_key
        self._get = get_json
        self._budget = daily_budget
        self._clock = clock
        self._day = int(clock() // 86_400)
        self._used = 0

    def __repr__(self) -> str:  # the key never appears in logs or tracebacks
        return f"GoogleReverseGeocoder(budget={self._budget}, used={self._used})"

    def reverse(self, latitude: float, longitude: float) -> dict:
        if not (_LAT[0] <= latitude <= _LAT[1] and _LNG[0] <= longitude <= _LNG[1]):
            return dict(UNAVAILABLE)
        today = int(self._clock() // 86_400)
        if today != self._day:
            self._day, self._used = today, 0
        if self._used >= self._budget:
            return dict(UNAVAILABLE)
        self._used += 1
        url = ENDPOINT + "?" + urlencode({"latlng": f"{latitude},{longitude}", "key": self._key})
        try:
            return parse_google_reverse(self._get(url))
        except Exception:  # a provider or network failure must never break the survey page
            return dict(UNAVAILABLE)
