"""M2 land location DTO and validation."""

from typing import Literal

from pydantic import BaseModel, ConfigDict, Field, model_validator


class LandLocation(BaseModel):
    """User-selected or externally verified locality metadata."""

    model_config = ConfigDict(extra="forbid", strict=True)

    locality: str | None = Field(default=None, min_length=1, max_length=200)
    source: Literal["USER_SELECTED", "GEOCODER_VERIFIED", "UNKNOWN"] = "UNKNOWN"
    longitude: float | None = Field(default=None, ge=-180, le=180, allow_inf_nan=False)
    latitude: float | None = Field(default=None, ge=-90, le=90, allow_inf_nan=False)

    @model_validator(mode="after")
    def validate_location(self):
        if (self.longitude is None) != (self.latitude is None):
            raise ValueError("Longitude and latitude must be provided together")

        has_location_data = (
            self.locality is not None
            or self.longitude is not None
        )

        if has_location_data and self.source == "UNKNOWN":
            raise ValueError(
                "Location details require an explicit source"
            )

        if self.source == "GEOCODER_VERIFIED" and (
            self.locality is None or self.longitude is None
        ):
            raise ValueError(
                "Verified locality requires a locality name and coordinates"
            )

        if self.source != "UNKNOWN" and not has_location_data:
            raise ValueError(
                "A location source requires locality or coordinates"
            )

        return self

    @property
    def status(self) -> str:
        if self.source == "GEOCODER_VERIFIED":
            return "VERIFIED"
        if self.locality is not None or self.longitude is not None:
            return "USER_PROVIDED"
        return "MISSING"
