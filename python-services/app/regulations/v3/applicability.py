"""Regulation applicability resolver (V3 Module 05).

Given authoritative rules and a project context, decide for each rule category whether exactly one
reviewed rule applies. Uncertainty is never resolved by picking a rule:

* jurisdiction unknown                → every category UNRESOLVED
* a rule needs a context fact we lack → UNRESOLVED (the missing facts are listed)
* two applicable rules disagree       → CONFLICT (both listed)
* no rule matches                     → INSUFFICIENT_EVIDENCE (not "no restriction")
* the rule set positively excludes it → NOT_APPLICABLE is never inferred here: absence of a matching
  rule is INSUFFICIENT_EVIDENCE. Callers may mark a category NOT_APPLICABLE only from an explicit
  project fact (for example: no parking requested), via ``not_applicable``.
"""

from __future__ import annotations

from dataclasses import dataclass, field
from datetime import date
from typing import Literal

from .rules import ApprovedRule, RuleCategory

ResolutionStatus = Literal["APPLICABLE", "NOT_APPLICABLE", "INSUFFICIENT_EVIDENCE", "UNRESOLVED", "CONFLICT"]


@dataclass(frozen=True)
class ProjectContext:
    """Verified facts about the project. ``None`` = not established (never guessed)."""

    jurisdictionId: str | None
    onDate: date
    zone: str | None = None
    buildingUse: str | None = None
    buildingType: str | None = None
    roadClass: str | None = None
    floors: int | None = None
    plotAreaM2: float | None = None


@dataclass(frozen=True)
class CategoryResolution:
    category: str
    status: ResolutionStatus
    rule: ApprovedRule | None = None
    candidates: tuple[ApprovedRule, ...] = ()
    missingFacts: tuple[str, ...] = ()
    requiresProfessionalReview: bool = False
    message: str = ""


@dataclass(frozen=True)
class ApplicabilityResult:
    resolutions: dict[str, CategoryResolution] = field(default_factory=dict)
    # Room-scoped categories (MIN_ROOM_AREA / MIN_ROOM_WIDTH) resolve per room type.
    roomResolutions: dict[tuple[str, str], CategoryResolution] = field(default_factory=dict)

    def get(self, category: str) -> CategoryResolution:
        return self.resolutions.get(
            category,
            CategoryResolution(category, "INSUFFICIENT_EVIDENCE", message="No reviewed rule was supplied."),
        )

    @property
    def syntheticOnly(self) -> bool:
        rules = [r.rule for r in (*self.resolutions.values(), *self.roomResolutions.values()) if r.rule]
        return bool(rules) and all(rule.synthetic for rule in rules)


ROOM_CATEGORIES = ("MIN_ROOM_AREA", "MIN_ROOM_WIDTH")
SITE_CATEGORIES: tuple[str, ...] = (
    "SETBACK_FRONT",
    "SETBACK_REAR",
    "SETBACK_SIDE",
    "ROAD_RESERVATION",
    "PLOT_COVERAGE_MAX",
    "FLOOR_AREA_RATIO_MAX",
    "BUILDING_HEIGHT_MAX",
    "FLOOR_COUNT_MAX",
    "MIN_PLOT_AREA",
    "MIN_STAIR_WIDTH",
    "MIN_PARKING_SPACES",
)


def _match(rule: ApprovedRule, ctx: ProjectContext, room_type: str | None) -> tuple[bool, tuple[str, ...]]:
    """(matches, missing facts). A rule with missing facts neither matches nor is excluded."""
    a = rule.applicability
    missing: list[str] = []

    if rule.effectiveFrom > ctx.onDate or (rule.effectiveTo is not None and ctx.onDate >= rule.effectiveTo):
        return False, ()
    if ctx.jurisdictionId not in a.jurisdictionIds:
        return False, ()

    def check(allowed: tuple[str, ...] | None, value: str | None, name: str) -> bool:
        if allowed is None:
            return True
        if value is None:
            missing.append(name)
            return True  # undecided; reported as missing
        return value in allowed

    ok = all(
        (
            check(a.zones, ctx.zone, "zone"),
            check(a.buildingUses, ctx.buildingUse, "buildingUse"),
            check(a.buildingTypes, ctx.buildingType, "buildingType"),
            check(a.roadClasses, ctx.roadClass, "roadClass"),
            check(a.roomTypes, room_type, "roomType"),
        )
    )
    if a.minFloors is not None or a.maxFloors is not None:
        if ctx.floors is None:
            missing.append("floors")
        else:
            ok = ok and (a.minFloors is None or ctx.floors >= a.minFloors)
            ok = ok and (a.maxFloors is None or ctx.floors <= a.maxFloors)
    if a.minPlotAreaM2 is not None or a.maxPlotAreaM2 is not None:
        if ctx.plotAreaM2 is None:
            missing.append("plotAreaM2")
        else:
            ok = ok and (a.minPlotAreaM2 is None or ctx.plotAreaM2 >= a.minPlotAreaM2)
            ok = ok and (a.maxPlotAreaM2 is None or ctx.plotAreaM2 < a.maxPlotAreaM2)
    if not ok:
        return False, ()
    return (not missing), tuple(sorted(set(missing)))


def _resolve(category: str, rules: list[ApprovedRule], ctx: ProjectContext, room_type: str | None) -> CategoryResolution:
    matched: list[ApprovedRule] = []
    undecided: list[ApprovedRule] = []
    missing: set[str] = set()
    for rule in rules:
        if rule.category != category:
            continue
        if room_type is not None and rule.applicability.roomTypes is None:
            continue  # room-scoped resolution only uses room-scoped rules
        ok, gaps = _match(rule, ctx, room_type)
        if ok:
            matched.append(rule)
        elif gaps:
            undecided.append(rule)
            missing.update(gaps)

    if undecided:
        return CategoryResolution(
            category, "UNRESOLVED", candidates=tuple(matched + undecided), missingFacts=tuple(sorted(missing)),
            message="A reviewed rule may apply, but project facts needed to decide are not established.",
        )
    if not matched:
        return CategoryResolution(category, "INSUFFICIENT_EVIDENCE", message="No reviewed rule applies to this project.")
    if len({(r.value, r.unit) for r in matched}) > 1:
        return CategoryResolution(
            category, "CONFLICT", candidates=tuple(matched),
            message="More than one reviewed rule applies with different values; a reviewer must resolve it.",
        )
    rule = matched[0]
    return CategoryResolution(
        category, "APPLICABLE", rule=rule, candidates=tuple(matched),
        requiresProfessionalReview=bool(rule.exceptions),
        message="Rule has exceptions that require professional review." if rule.exceptions else "",
    )


def resolve_applicability(
    rules: tuple[ApprovedRule, ...] | list[ApprovedRule],
    ctx: ProjectContext,
    *,
    room_types: tuple[str, ...] = (),
    not_applicable: tuple[RuleCategory, ...] = (),
) -> ApplicabilityResult:
    """Resolve every site category (and room categories for ``room_types``) against ``ctx``.

    ``rules`` must already have passed :func:`authoritative_rules`.
    """
    rules = list(rules)
    out: dict[str, CategoryResolution] = {}
    rooms: dict[tuple[str, str], CategoryResolution] = {}
    if ctx.jurisdictionId is None:
        msg = "Planning jurisdiction is not confirmed; no rule can be selected."
        for category in SITE_CATEGORIES:
            out[category] = CategoryResolution(category, "UNRESOLVED", missingFacts=("jurisdictionId",), message=msg)
        for room_type in room_types:
            for category in ROOM_CATEGORIES:
                rooms[(category, room_type)] = CategoryResolution(
                    category, "UNRESOLVED", missingFacts=("jurisdictionId",), message=msg
                )
        return ApplicabilityResult(out, rooms)

    for category in SITE_CATEGORIES:
        if category in not_applicable:
            out[category] = CategoryResolution(category, "NOT_APPLICABLE", message="Excluded by an explicit project fact.")
        else:
            out[category] = _resolve(category, rules, ctx, None)
    for room_type in room_types:
        for category in ROOM_CATEGORIES:
            rooms[(category, room_type)] = _resolve(category, rules, ctx, room_type)
    return ApplicabilityResult(out, rooms)
