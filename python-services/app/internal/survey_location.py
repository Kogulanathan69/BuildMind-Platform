"""Internal route: compare the selected project location with a survey's stated location. Offline; no geocoder."""
from typing import Annotated, Literal

from pydantic import Field

from app.geometry.footprint.contracts import ContractModel
from app.survey.location_check import USED_KEYS, check_location

SCHEMA = "captain-survey-location/1"
Value = Annotated[str, Field(max_length=300)]
SurveyKey = Literal["district", "province", "coordinates", "village", "town", "street", "gn_division", "ds_division",
                    "postal_address"]
assert set(SurveyKey.__args__) == set(USED_KEYS)


class SelectedLocation(ContractModel):
    localityName: Annotated[str, Field(max_length=200)]
    latitude: Annotated[float, Field(ge=-90, le=90)] | None = None
    longitude: Annotated[float, Field(ge=-180, le=180)] | None = None


class SurveyLocationRequest(ContractModel):
    schemaVersion: Literal["captain-survey-location/1"]
    selected: SelectedLocation | None = None
    survey: dict[SurveyKey, Value]


def compare(request: SurveyLocationRequest) -> dict:
    selected = request.selected.model_dump() if request.selected else None
    return {"schemaVersion": SCHEMA, **check_location(selected, dict(request.survey), None)}
