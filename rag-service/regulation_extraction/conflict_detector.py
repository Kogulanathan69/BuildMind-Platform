"""Conflict detection across overlapping candidate regulations without silent auto-resolution."""

from __future__ import annotations

import hashlib
import math
from typing import Iterable

from app.constraints import CONDITION_RULES, Condition as CoreCondition, _intersect, _region
from .schemas import CandidateRule, ConditionExpr, ConflictFlag


def _to_core_conditions(conditions: Iterable[ConditionExpr]) -> list[CoreCondition]:
    out: list[CoreCondition] = []
    for cond in conditions:
        if cond.field in CONDITION_RULES and cond.comparator in ("<", "<=", ">", ">=", "=="):
            if isinstance(cond.value, (int, float)) and cond.unit == CONDITION_RULES[cond.field][0]:
                out.append(
                    CoreCondition(
                        field=cond.field,  # type: ignore[arg-type]
                        comparator=cond.comparator,  # type: ignore[arg-type]
                        value=float(cond.value),
                        unit=cond.unit,  # type: ignore[arg-type]
                    )
                )
    return out


def _conditions_overlap(a: CandidateRule, b: CandidateRule) -> bool:
    if a.applicability.zone and b.applicability.zone and a.applicability.zone != b.applicability.zone:
        return False
    if a.applicability.buildingType and b.applicability.buildingType and a.applicability.buildingType != b.applicability.buildingType:
        return False
    ra = _region(_to_core_conditions(a.applicability.conditions))
    rb = _region(_to_core_conditions(b.applicability.conditions))
    if ra is None or rb is None:
        return False
    unbounded = (-math.inf, False, math.inf, False)
    return all(_intersect(ra.get(f, unbounded), rb.get(f, unbounded)) is not None for f in set(ra) | set(rb))


def _dates_overlap(a: CandidateRule, b: CandidateRule) -> bool:
    a_start = a.effectiveFrom or None
    a_end = a.effectiveTo or None
    b_start = b.effectiveFrom or None
    b_end = b.effectiveTo or None
    if a_start and b_end and a_start > b_end:
        return False
    if b_start and a_end and b_start > a_end:
        return False
    return True


def _conflict_id(rule_a: str, rule_b: str, ctype: str) -> str:
    pair = "|".join(sorted((rule_a, rule_b)) + [ctype])
    return f"CONF-{hashlib.sha256(pair.encode()).hexdigest()[:10].upper()}"


def flag_conflicts(candidates: list[CandidateRule]) -> tuple[list[CandidateRule], list[ConflictFlag]]:
    """Detect overlapping contradictory values, effective dates, or exceptions; never pick a winner."""
    conflicts: list[ConflictFlag] = []
    rule_conflict_map: dict[str, list[str]] = {c.ruleId: list(c.conflictIds) for c in candidates}

    active_candidates = [c for c in candidates if c.duplicateOf is None]
    for i, a in enumerate(active_candidates):
        for b in active_candidates[i + 1:]:
            if a.ruleType != b.ruleType:
                continue
            jur_a = (a.applicability.jurisdictionId or "").casefold()
            jur_b = (b.applicability.jurisdictionId or "").casefold()
            # National Gazette / broad rules overlap with named local council only when flagged separately, or same jurisdiction.
            same_jur = jur_a == jur_b
            national_vs_local = (not jur_a and bool(jur_b)) or (not jur_b and bool(jur_a))
            if not same_jur and not national_vs_local:
                continue
            if not (_conditions_overlap(a, b) and _dates_overlap(a, b)):
                continue

            val_differs = (
                a.constraint.operator != b.constraint.operator
                or abs(a.constraint.value - b.constraint.value) > 1e-6
                or a.constraint.unit != b.constraint.unit
            )
            exc_differs = bool(a.exceptions) != bool(b.exceptions)
            if not val_differs and not exc_differs:
                continue

            if national_vs_local:
                ctype = "JURISDICTION_OVERLAP"
                reason = "Broad/national and jurisdiction-specific rules state differing constraints."
            elif val_differs:
                ctype = "VALUE_MISMATCH"
                reason = (
                    f"Overlapping {a.ruleType} candidates specify differing values "
                    f"({a.constraint.operator} {a.constraint.value} {a.constraint.unit} vs "
                    f"{b.constraint.operator} {b.constraint.value} {b.constraint.unit})."
                )
            else:
                ctype = "EXCEPTION_CONTRADICTION"
                reason = "Overlapping candidates differ in documented exceptions."

            cid = _conflict_id(a.ruleId, b.ruleId, ctype)
            conflicts.append(
                ConflictFlag(
                    conflictId=cid,
                    conflictType=ctype,  # type: ignore[arg-type]
                    ruleIds=sorted((a.ruleId, b.ruleId)),
                    ruleType=a.ruleType,
                    jurisdictionId=a.applicability.jurisdictionId or b.applicability.jurisdictionId,
                    reason=reason,
                )
            )
            rule_conflict_map[a.ruleId].append(cid)
            rule_conflict_map[b.ruleId].append(cid)

    updated = [
        c.model_copy(update={"conflictIds": list(dict.fromkeys(rule_conflict_map[c.ruleId]))})
        for c in candidates
    ]
    return updated, conflicts
