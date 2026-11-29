"""Measurement & numeral parser + lossless unit normalization preserving original values."""

from __future__ import annotations

import math
import re

from .schemas import ConstraintSpec, Measurement, NormalizedUnit

WORD_NUMBERS: dict[str, float] = {
    "one": 1.0,
    "two": 2.0,
    "three": 3.0,
    "four": 4.0,
    "five": 5.0,
    "six": 6.0,
    "seven": 7.0,
    "eight": 8.0,
    "nine": 9.0,
    "ten": 10.0,
    "eleven": 11.0,
    "twelve": 12.0,
    "thirteen": 13.0,
    "fourteen": 14.0,
    "fifteen": 15.0,
    "sixteen": 16.0,
    "seventeen": 17.0,
    "eighteen": 18.0,
    "nineteen": 19.0,
    "twenty": 20.0,
    "thirty": 30.0,
    "forty": 40.0,
    "fifty": 50.0,
    "sixty": 60.0,
    "seventy": 70.0,
    "eighty": 80.0,
    "ninety": 90.0,
    "hundred": 100.0,
}

# Exact conversion factors to SI canonical units.
_LENGTH_TO_M: dict[str, float] = {
    "m": 1.0,
    "meter": 1.0,
    "meters": 1.0,
    "metre": 1.0,
    "metres": 1.0,
    "mm": 0.001,
    "millimeter": 0.001,
    "millimeters": 0.001,
    "millimetre": 0.001,
    "millimetres": 0.001,
    "cm": 0.01,
    "centimeter": 0.01,
    "centimeters": 0.01,
    "centimetre": 0.01,
    "centimetres": 0.01,
    "ft": 0.3048,
    "foot": 0.3048,
    "feet": 0.3048,
}

_AREA_TO_M2: dict[str, float] = {
    "m2": 1.0,
    "m²": 1.0,
    "sqm": 1.0,
    "sq m": 1.0,
    "sq.m": 1.0,
    "square metre": 1.0,
    "square metres": 1.0,
    "square meter": 1.0,
    "square meters": 1.0,
    "sqft": 0.09290304,
    "sq ft": 0.09290304,
    "sq.ft": 0.09290304,
    "square feet": 0.09290304,
    "square foot": 0.09290304,
    "perch": 25.29285264,
    "perches": 25.29285264,
}

_PERCENT_UNITS = {"%", "percent", "percentage", "per cent"}
_COUNT_UNITS = {"count", "space", "spaces", "unit", "units", "floor", "floors", "storey", "storeys", "bay", "bays", "slot", "slots"}
_RATIO_UNITS = {"ratio", "far"}


def parse_number_token(text: str) -> float | None:
    """Parse digits or English number words ('sixty five' -> 65.0) cleanly."""
    cleaned = text.strip().lower().replace(",", "")
    if not cleaned:
        return None
    if re.fullmatch(r"\d+(?:\.\d+)?", cleaned):
        return float(cleaned)
    parts = [p for p in re.split(r"[\s-]+", cleaned) if p]
    if not parts:
        return None
    if len(parts) == 1 and parts[0] in WORD_NUMBERS:
        return WORD_NUMBERS[parts[0]]
    if len(parts) == 2 and parts[0] in WORD_NUMBERS and parts[1] in WORD_NUMBERS:
        first, second = WORD_NUMBERS[parts[0]], WORD_NUMBERS[parts[1]]
        if first >= 20 and second < 10:
            return first + second
    return None


def normalize_measurement(value: float, unit: str) -> tuple[float, NormalizedUnit]:
    """Normalize a finite measurement to SI / canonical unit without mutating original."""
    if not math.isfinite(value) or value < 0:
        raise ValueError("Measurement value must be finite and non-negative.")
    key = re.sub(r"\s+", " ", unit.strip().lower())
    if key in _LENGTH_TO_M:
        return (round(value * _LENGTH_TO_M[key], 6), "m")
    if key in _AREA_TO_M2:
        return (round(value * _AREA_TO_M2[key], 6), "m2")
    if key in _PERCENT_UNITS:
        return (round(value, 6), "percent")
    if key in _RATIO_UNITS:
        return (round(value, 6), "ratio")
    if key in _COUNT_UNITS:
        return (round(value, 6), "count")
    raise ValueError(f"Unsupported measurement unit: {unit!r}")


def normalize_constraint(operator: str, original: Measurement) -> ConstraintSpec:
    norm_val, norm_unit = normalize_measurement(original.value, original.unit)
    return ConstraintSpec(operator=operator, value=norm_val, unit=norm_unit)  # type: ignore[arg-type]
