"""SYNTHETIC regulatory fixtures for V3 tests.

Every value here is invented for testing the machinery. None of it is a Sri Lankan regulation, and
no value may be copied into runtime defaults. Each rule is marked ``synthetic=True`` and cites the
synthetic document ``SYNTHETIC-FIXTURE``.
"""

from __future__ import annotations

from datetime import date

from app.regulations.v3.rules import CATEGORY_OPERATORS, CATEGORY_UNITS, ApprovedRule

JURISDICTION = "SYNTH-AUTHORITY-1"
ON_DATE = date(2026, 12, 1)


def rule(category: str, value: float, *, rule_id: str | None = None, version: int = 1, synthetic: bool = True,
         publication: str = "PUBLISHED", exceptions: tuple[str, ...] = (), **applicability) -> ApprovedRule:
    return ApprovedRule.model_validate(
        {
            "ruleId": rule_id or f"SYN-{category}",
            "version": version,
            "category": category,
            "operator": CATEGORY_OPERATORS[category],
            "value": value,
            "unit": CATEGORY_UNITS[category],
            "applicability": {"jurisdictionIds": (JURISDICTION,), **applicability},
            "exceptions": exceptions,
            "source": {
                "documentId": "SYNTHETIC-FIXTURE",
                "documentVersion": "test",
                "issuingAuthority": "Synthetic test authority (not real)",
                "pdfPage": 1,
                "clause": "T.1",
                "originalText": "Synthetic test clause. Not a real regulation.",
            },
            "effectiveFrom": date(2020, 1, 1),
            "review": {
                "status": "APPROVED",
                "reviewerId": "synthetic-reviewer",
                "reviewedOn": date(2026, 1, 1),
                "evidenceNote": "Synthetic fixture for automated tests.",
            },
            "publication": publication,
            "synthetic": synthetic,
        }
    )


def full_synthetic_set() -> list[ApprovedRule]:
    return [
        rule("SETBACK_FRONT", 3.0),
        rule("SETBACK_REAR", 2.0),
        rule("SETBACK_SIDE", 1.0),
        rule("PLOT_COVERAGE_MAX", 60.0),
        rule("FLOOR_AREA_RATIO_MAX", 1.5),
        rule("BUILDING_HEIGHT_MAX", 10.0),
        rule("FLOOR_COUNT_MAX", 3),
    ]
