"""Does the location the customer selected agree with what the survey says? Provider independent, offline.

Only names that were actually written are compared. A distance is measured only when the survey itself states
coordinates. A geocoder is a port: its answer may be passed in by an authorised provider, and none is configured.
Nothing is moved, replaced or verified: the exact parcel is never verified here.

Documented tolerances for stated coordinates (their datum is unverified, so they are generous):
  up to 250 m     consistent
  250 m to 2 km   possible match
  over 2 km       possible mismatch (distance alone is never a clear mismatch)
"""
import re
from math import asin, cos, radians, sin, sqrt

from app.survey import places

CONSISTENT_METRES = 250.0
POSSIBLE_METRES = 2_000.0
PLACE_KEYS = ("village", "town", "street", "gn_division", "ds_division", "postal_address")
USED_KEYS = ("district", "province", "coordinates", *PLACE_KEYS)
_ABBREVIATIONS = ((r"\brd\b\.?", "road"), (r"\bst\b\.?(?!\s+[A-Z])", "street"), (r"\bmw\b\.?", "mawatha"))
_ROADS = re.compile(r"[\w.'-]+\s+(?:road|street|mawatha|lane|rd\b|veethy)", re.IGNORECASE)


def _name(text: str) -> str:
    text = re.sub(r"\([^)]*\)", " ", text or "")  # a division code such as (J/12)
    for pattern, word in _ABBREVIATIONS:
        text = re.sub(pattern, word, text, flags=re.IGNORECASE)
    return places.normalise(text)


def _districts_in(locality: str) -> list[str]:
    return places.districts_named_in(_ROADS.sub(" ", locality))


def _coordinates(text: str | None) -> tuple[float, float] | None:
    found = re.fullmatch(r"\s*(-?\d{1,2}(?:\.\d+)?)\s*,\s*(-?\d{1,3}(?:\.\d+)?)\s*", text or "")
    if not found:
        return None
    latitude, longitude = float(found[1]), float(found[2])
    return (latitude, longitude) if 5.5 <= latitude <= 10.2 and 79.3 <= longitude <= 82.2 else None


def _metres(a: tuple[float, float], b: tuple[float, float]) -> float:
    (lat1, lon1), (lat2, lon2) = [(radians(p[0]), radians(p[1])) for p in (a, b)]
    h = sin((lat2 - lat1) / 2) ** 2 + cos(lat1) * cos(lat2) * sin((lon2 - lon1) / 2) ** 2
    return 2 * 6_371_000 * asin(sqrt(h))


def check_location(selected: dict | None, survey: dict, geocoded: dict | None = None) -> dict:
    survey = {key: str(value).strip() for key, value in survey.items() if key in USED_KEYS and value}
    evidence = [{"source": "SURVEY", "field": key, "value": value} for key, value in survey.items()]
    if selected:
        evidence.insert(0, {"source": "SELECTED", "field": "localityName", "value": selected.get("localityName") or ""})

    def answer(outcome: str, reasons: list[str], uncertainty: list[str], distance: float | None = None) -> dict:
        return {"outcome": outcome, "exactParcel": "NOT_VERIFIED", "reasons": reasons, "evidence": evidence,
                "distanceMetres": None if distance is None else round(distance, 1),
                "requiresAcknowledgement": outcome in ("POSSIBLE_MISMATCH", "CLEAR_MISMATCH"),
                "uncertainty": [*uncertainty, "This comparison cannot identify or verify the exact parcel."]}

    if not selected:
        return answer("INSUFFICIENT_INFORMATION", ["No location has been selected for this project."], [])
    if not survey:
        return answer("INSUFFICIENT_INFORMATION", ["The survey states no place that can be compared."], [])

    locality = selected.get("localityName") or ""
    clear: list[str] = []
    mismatch: list[str] = []
    agree: list[str] = []
    partial: list[str] = []
    uncertainty: list[str] = []

    district = places.district_key(survey.get("district", ""))
    province = places.province_key(survey.get("province", ""))
    if district and province and places.province_of(district) != province:
        uncertainty.append("The survey's own district and province do not belong together.")

    named = _districts_in(locality)
    if district and named:
        if district in named:
            partial.append("The area name you entered names the district stated on the survey.")
        else:
            clear.append("The area name you entered names a different district from the survey.")

    typed = _name(locality)
    for key in PLACE_KEYS:
        stated = _name(survey.get(key, ""))
        if len(stated) >= 4 and len(typed) >= 4 and (stated in typed or typed in stated):
            partial.append(f"The area name you entered matches the survey's {key.replace('_', ' ')}.")
            break

    distance = None
    stated_point = _coordinates(survey.get("coordinates"))
    latitude, longitude = selected.get("latitude"), selected.get("longitude")
    if stated_point and latitude is not None and longitude is not None:
        distance = _metres((latitude, longitude), stated_point)
        uncertainty.append("The datum of the survey's coordinates has not been verified.")
        measured = f"The pin is about {distance:.0f} m from the coordinates stated on the survey."
        if distance <= CONSISTENT_METRES:
            agree.append(measured)
        elif distance <= POSSIBLE_METRES:
            partial.append(measured)
        else:
            mismatch.append(measured)

    approximate = False
    geocoder_down = False
    if geocoded and geocoded.get("status") in ("UNAVAILABLE", "ZERO_RESULTS"):
        geocoder_down = True
        uncertainty.append(
            "The geocoding service could not be reached, so the pin position was not compared with the survey's "
            "place names." if geocoded.get("status") == "UNAVAILABLE" else
            "The geocoding service returned no place for the pin, so its position was not compared with the "
            "survey's place names.")
    elif geocoded:
        approximate = geocoded.get("locationType") in ("APPROXIMATE", "GEOMETRIC_CENTER", "RANGE_INTERPOLATED")
        found_district = places.district_key(geocoded.get("district") or "")
        found_province = places.province_key(geocoded.get("province") or "")
        if district and found_district and found_district != district:
            clear.append("The geocoding service places the pin in a different district from the survey.")
        elif province and found_province and found_province != province:
            clear.append("The geocoding service places the pin in a different province from the survey.")
        else:
            village, stated = _name(geocoded.get("village") or ""), _name(survey.get("village", ""))
            if village and stated and village != stated:
                mismatch.append("The geocoding service places the pin in a different village from the survey.")
            elif village and stated and district and found_district == district:
                agree.append("The geocoding service places the pin in the survey's district and village.")
            elif district and found_district == district:
                partial.append("The geocoding service places the pin in the survey's district.")
        if approximate:
            uncertainty.append("The geocoding result is approximate, so the agreement is approximate too.")
    else:
        uncertainty.append("The pin position itself was not compared with the survey's place names: no authorised "
                           "geocoding service is configured.")

    if clear:
        return answer("CLEAR_MISMATCH", clear + mismatch, uncertainty, distance)
    if mismatch:
        return answer("POSSIBLE_MISMATCH", mismatch + partial, uncertainty, distance)
    if agree:
        return answer("APPROXIMATE_CONSISTENT" if approximate else "CONSISTENT", agree + partial, uncertainty, distance)
    if partial:
        return answer("POSSIBLE_MATCH", partial, uncertainty, distance)
    if geocoder_down:
        return answer("GEOCODING_UNAVAILABLE", [
            "The pin position could not be compared with the survey's place names."], uncertainty, distance)
    return answer("VALIDATION_UNAVAILABLE", [
        "Nothing in the selected location can be compared with the survey. A pin position cannot be compared with "
        "place names without an authorised geocoding service."], uncertainty, distance)
