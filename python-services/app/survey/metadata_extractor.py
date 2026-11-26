"""Conservative extraction of explicitly labelled survey metadata.

When multiple distinct labelled values are found, the first source value is
retained for review and marked REVIEW_REQUIRED. The extractor never chooses
between conflicting source values automatically.
"""

import math
import re
from uuid import UUID

from app.survey.contracts import (
    ExtractedArea,
    ExtractedTextValue,
    SourceReference,
)
from app.survey.page_text import PageText


_LOT_PATTERN = re.compile(
    r"\b(?:lot|block)\s*(?:number|no\.?|#)\s*[:=-]?\s*"
    r"([A-Za-z0-9][A-Za-z0-9/-]{0,49})\b",
    re.IGNORECASE,
)

_AREA_PATTERN = re.compile(
    r"\b(?:reported\s+)?(?:land\s+)?(?:area|extent)\s*[:=-]?\s*"
    r"(\d+(?:\.\d+)?)\s*"
    r"(m2|m²|sq\.?\s*m|square\s+met(?:er|re)s?|"
    r"ft2|ft²|sq\.?\s*ft|square\s+feet)\b",
    re.IGNORECASE,
)


def _source(file_id: UUID, page: PageText, line: str) -> SourceReference:
    return SourceReference(
        file_id=file_id,
        page_number=page.page_number,
        reference_text=line[:500],
    )


def extract_lot_reference(
    file_id: UUID,
    pages: tuple[PageText, ...],
) -> ExtractedTextValue | None:
    """Extract labelled lot references and flag conflicting values."""

    matches: list[ExtractedTextValue] = []

    for page in pages:
        for line in page.text.splitlines():
            for match in _LOT_PATTERN.finditer(line):
                matches.append(
                    ExtractedTextValue(
                        value=match.group(1),
                        source=_source(file_id, page, line),
                    )
                )

    if not matches:
        return None

    if len({item.value.casefold() for item in matches}) > 1:
        return matches[0].model_copy(
            update={"review_status": "REVIEW_REQUIRED"}
        )

    return matches[0]


def extract_reported_area(
    file_id: UUID,
    pages: tuple[PageText, ...],
) -> ExtractedArea | None:
    """Extract labelled reported areas and flag conflicting values/units."""

    matches: list[ExtractedArea] = []

    for page in pages:
        for line in page.text.splitlines():
            for match in _AREA_PATTERN.finditer(line):
                value = float(match.group(1))

                if not math.isfinite(value) or value <= 0:
                    continue

                raw_unit = re.sub(r"\s+", " ", match.group(2).lower()).strip()

                unit = (
                    "m2"
                    if raw_unit in {
                        "m2", "m²", "sq m", "sq. m",
                        "square meter", "square meters",
                        "square metre", "square metres",
                    }
                    else "ft2"
                )

                matches.append(
                    ExtractedArea(
                        value=value,
                        unit=unit,
                        source=_source(file_id, page, line),
                    )
                )

    if not matches:
        return None

    if len({(item.value, item.unit) for item in matches}) > 1:
        return matches[0].model_copy(
            update={"review_status": "REVIEW_REQUIRED"}
        )

    return matches[0]
