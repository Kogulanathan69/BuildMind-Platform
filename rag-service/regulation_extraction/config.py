"""Configuration and provider safety policies for regulation extraction."""

from __future__ import annotations

from typing import Literal

from pydantic import BaseModel, ConfigDict, Field, model_validator


class ExtractionConfig(BaseModel):
    """Controls extraction mode while enforcing offline/fail-closed AI provider boundaries."""

    model_config = ConfigDict(extra="forbid", frozen=True)

    ai_provider: Literal["none", "local", "external_disabled"] = "none"
    allow_external_ai: bool = False
    max_pages_per_document: int = Field(default=2000, ge=1, le=5000)
    max_table_rows: int = Field(default=500, ge=1, le=5000)
    max_candidates_per_document: int = Field(default=2000, ge=1, le=10000)
    default_country: str = Field(default="LK", min_length=2, max_length=8)
    synthetic_mode: bool = False

    @model_validator(mode="after")
    def _external_provider_guard(self) -> "ExtractionConfig":
        if self.ai_provider == "external_disabled" or (self.allow_external_ai and self.ai_provider == "none"):
            raise ValueError("External AI extraction is disabled without explicit provider approval.")
        return self
