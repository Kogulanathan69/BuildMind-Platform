"""Applicability condition parser supporting numeric intervals and unresolved conditionals."""

from __future__ import annotations

import re

from .schemas import ConditionExpr
from .unit_normalizer import normalize_measurement

_COMP_MAP = {
    "exceeding": ">",
    "more than": ">",
    "greater than": ">",
    "above": ">",
    "at least": ">=",
    "not less than": ">=",
    "minimum": ">=",
    ">=": ">=",
    "not exceeding": "<=",
    "less than or equal to": "<=",
    "up to": "<=",
    "maximum": "<=",
    "<=": "<=",
    "less than": "<",
    "under": "<",
    "below": "<",
    "<": "<",
    ">": ">",
    "==": "==",
    "=": "==",
}

_NUMERIC_COND_PATTERNS: list[tuple[str, re.Pattern[str]]] = [
    (
        "road_width_m",
        re.compile(
            r"(?i)(?:where|when|if|for)?\s*(?:abutting\s+)?road\s+width\s+(?:is\s+)?(?P<comp>not\s+less\s+than|at\s+least|not\s+exceeding|exceeding|more\s+than|greater\s+than|less\s+than|above|below|under|up\s+to|>=|<=|>|<|==|=)\s*(?P<val>\d+(?:\.\d+)?)\s*(?P<unit>metres?|meters?|m|feet|foot|ft)\b"
        ),
    ),
    (
        "plot_area_m2",
        re.compile(
            r"(?i)(?:where|when|if|for)?\s*(?:plot\s+(?:area|extent)|extent)\s+(?:is\s+)?(?P<comp>not\s+less\s+than|at\s+least|not\s+exceeding|exceeding|more\s+than|greater\s+than|less\s+than|above|below|under|up\s+to|>=|<=|>|<|==|=)\s*(?P<val>\d+(?:\.\d+)?)\s*(?P<unit>sq\.?\s*m|m2|m²|sqm|sq\.?\s*ft|sqft|perches?|perch)\b"
        ),
    ),
    (
        "building_height_m",
        re.compile(
            r"(?i)(?:where|when|if|for)?\s*building\s+height\s+(?:is\s+)?(?P<comp>not\s+less\s+than|at\s+least|not\s+exceeding|exceeding|more\s+than|greater\s+than|less\s+than|above|below|under|up\s+to|>=|<=|>|<|==|=)\s*(?P<val>\d+(?:\.\d+)?)\s*(?P<unit>metres?|meters?|m|feet|foot|ft)\b"
        ),
    ),
    (
        "floors",
        re.compile(
            r"(?i)(?:where|when|if|for)?\s*(?:number\s+of\s+)?(?:floors|storeys)\s+(?:is\s+|exceeds\s+)?(?P<comp>not\s+less\s+than|at\s+least|not\s+exceeding|exceeding|more\s+than|greater\s+than|less\s+than|above|below|under|up\s+to|>=|<=|>|<|==|=)?\s*(?P<val>\d+)\s*(?:floors?|storeys?)\b"
        ),
    ),
]

_ZONE_RE = re.compile(r"(?i)\bin\s+(?:a|an|the)?\s*([a-z][a-z\s-]{2,40}?)\s+zone\b")
_USE_RE = re.compile(r"(?i)\b(residential|commercial|mixed\s+development|industrial)\s+(?:building|buildings|use|development)\b")
_COMPLEX_COND_RE = re.compile(
    r"(?i)\b(?:where\s+corner\s+splay|adjacent\s+to\s+waterway|slope\s+exceeds|special\s+approval\s+by\s+commission)\b[^.;]*"
)


def parse_conditions(text: str) -> tuple[list[ConditionExpr], list[str]]:
    """Extract typed numeric/zone conditions plus flag unsupported conditional clauses."""
    conditions: list[ConditionExpr] = []
    unresolved: list[str] = []

    for field_name, rx in _NUMERIC_COND_PATTERNS:
        for match in rx.finditer(text):
            comp_raw = (match.groupdict().get("comp") or ">=").strip().lower()
            comp_norm = _COMP_MAP.get(re.sub(r"\s+", " ", comp_raw), ">=")
            val = float(match.group("val"))
            raw_unit = match.groupdict().get("unit") or "count"
            try:
                norm_val, norm_unit = normalize_measurement(val, raw_unit)
            except ValueError:
                unresolved.append(match.group(0).strip())
                continue
            conditions.append(
                ConditionExpr(
                    field=field_name,
                    comparator=comp_norm,  # type: ignore[arg-type]
                    value=norm_val,
                    unit=norm_unit,
                    rawText=match.group(0).strip(),
                )
            )

    for z_match in _ZONE_RE.finditer(text):
        conditions.append(
            ConditionExpr(
                field="zone",
                comparator="==",
                value=z_match.group(1).strip().lower(),
                unit=None,
                rawText=z_match.group(0).strip(),
            )
        )

    for u_match in _USE_RE.finditer(text):
        conditions.append(
            ConditionExpr(
                field="building_use",
                comparator="==",
                value=re.sub(r"\s+", "_", u_match.group(1).strip().lower()),
                unit=None,
                rawText=u_match.group(0).strip(),
            )
        )

    for complex_m in _COMPLEX_COND_RE.finditer(text):
        unresolved.append(complex_m.group(0).strip())

    return conditions, list(dict.fromkeys(unresolved))
