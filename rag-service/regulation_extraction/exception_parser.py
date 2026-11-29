"""Exception and exemption clause extractor preserving legal qualifiers intact."""

from __future__ import annotations

import re

from .schemas import ExceptionClause

_TRIGGER_WORDS = r"(?:unless|except\s+where|except\s+for|except|provided\s+that|subject\s+to|notwithstanding|exempt\s+from)"
_EXCEPTION_RE = re.compile(
    rf"(?is)\b(?P<trigger>{_TRIGGER_WORDS})\b\s*(?P<body>.+?)(?=(?:,\s*|\s+){_TRIGGER_WORDS}\b|[.;]|$)"
)


def parse_exceptions(text: str, *, clause: str | None = None) -> list[ExceptionClause]:
    """Preserve every exception/exemption qualifier attached to a regulation clause."""
    exceptions: list[ExceptionClause] = []
    seen: set[str] = set()
    for match in _EXCEPTION_RE.finditer(text):
        trigger = re.sub(r"\s+", " ", match.group("trigger").strip().lower())
        body = match.group("body").strip()
        key = f"{trigger}:{body.lower()}"
        if key in seen:
            continue
        seen.add(key)
        exceptions.append(
            ExceptionClause(
                clause=clause,
                trigger=trigger,
                description=f"{match.group('trigger').strip()} {body}",
            )
        )
    return exceptions
