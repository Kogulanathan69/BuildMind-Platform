"""Deterministic per-rule regulation validation (V3 Module 12).

Checks an authoritative ``bm-geometry/3.0`` document against the rules resolved by the V3 applicability
resolver. Every check reports the measured value, the limit, the measurement basis and the rule's provenance.

Outcomes
--------
PASS                  measured value satisfies an applicable reviewed rule on the stated basis
FAIL                  measured value violates it
REVIEW_REQUIRED       a rule may apply but is unresolved or conflicting, has exceptions, depends on design
                      heights or a measurement datum a reviewer must confirm, or the quantity is not modelled
INSUFFICIENT_EVIDENCE no reviewed rule applies (never read as "unrestricted")
NOT_APPLICABLE        excluded by an explicit project fact

The summary never states compliance: the best overall result is ``NO_FAILURES_IN_EVALUATED_RULES``.
"""

from __future__ import annotations

from dataclasses import dataclass, field
from typing import Literal

from .applicability import ApplicabilityResult, CategoryResolution

Outcome = Literal["PASS", "FAIL", "REVIEW_REQUIRED", "INSUFFICIENT_EVIDENCE", "NOT_APPLICABLE"]
VALIDATOR_VERSION = "bm-regulation-validation/3.0"
TOL = 1e-6


@dataclass(frozen=True)
class RuleCheck:
    category: str
    scope: str  # "building", "site", or an entity id (space / parcel edge)
    outcome: Outcome
    measured: float | None
    limit: float | None
    operator: str | None
    unit: str | None
    basis: str
    ruleId: str | None = None
    ruleVersion: int | None = None
    synthetic: bool | None = None
    sourceDocument: str | None = None
    sourcePage: int | None = None
    note: str = ""


@dataclass(frozen=True)
class ValidationReport:
    validatorVersion: str
    checks: tuple[RuleCheck, ...]
    counts: dict[str, int]
    overall: Literal["FAILURES_FOUND", "REVIEW_REQUIRED", "NO_FAILURES_IN_EVALUATED_RULES", "NOTHING_EVALUATED"]
    syntheticEvidence: bool
    notices: tuple[str, ...] = field(default_factory=tuple)


def _compare(measured: float, operator: str, limit: float) -> bool:
    return measured <= limit + TOL if operator == "<=" else measured >= limit - TOL


def _check(res: CategoryResolution, scope: str, measured: float | None, basis: str, *,
           review_if_pass: str = "", unmodelled: str = "") -> RuleCheck:
    rule = res.rule
    common = dict(category=res.category, scope=scope, basis=basis)
    if res.status == "NOT_APPLICABLE":
        return RuleCheck(outcome="NOT_APPLICABLE", measured=measured, limit=None, operator=None, unit=None,
                         note=res.message, **common)
    if res.status == "INSUFFICIENT_EVIDENCE":
        return RuleCheck(outcome="INSUFFICIENT_EVIDENCE", measured=measured, limit=None, operator=None, unit=None,
                         note=res.message, **common)
    if res.status in ("UNRESOLVED", "CONFLICT"):
        detail = (f"missing facts: {', '.join(res.missingFacts)}" if res.status == "UNRESOLVED"
                  else "conflicting rules: " + ", ".join(f"{r.ruleId} v{r.version}" for r in res.candidates))
        return RuleCheck(outcome="REVIEW_REQUIRED", measured=measured, limit=None, operator=None, unit=None,
                         note=f"{res.status.lower()}: {detail}", **common)
    assert rule is not None
    prov = dict(limit=rule.value, operator=rule.operator, unit=rule.unit, ruleId=rule.ruleId,
                ruleVersion=rule.version, synthetic=rule.synthetic, sourceDocument=rule.source.documentId,
                sourcePage=rule.source.pdfPage)
    if measured is None:
        return RuleCheck(outcome="REVIEW_REQUIRED", measured=None, note=unmodelled or "Quantity not modelled.",
                         **common, **prov)
    ok = _compare(measured, rule.operator, rule.value)
    if not ok:
        return RuleCheck(outcome="FAIL", measured=round(measured, 6), **common, **prov)
    notes = [n for n in (review_if_pass, "Rule exceptions require professional review." if rule.exceptions else "") if n]
    if notes:
        return RuleCheck(outcome="REVIEW_REQUIRED", measured=round(measured, 6), note=" ".join(notes), **common, **prov)
    return RuleCheck(outcome="PASS", measured=round(measured, 6), **common, **prov)


def _bbox(polygon: list[dict]) -> tuple[float, float, float, float]:
    xs = [p["x"] for p in polygon]
    ys = [p["y"] for p in polygon]
    return min(xs), min(ys), max(xs), max(ys)


def _outline(doc: dict):
    """Ground-floor outer wall face: the union of the ground-floor spaces grown by half the exterior wall (mitred).

    This is the same shape the generation engine fits inside the buildable region, so a setback is measured to the
    walls that exist. A bounding rectangle is not used: for an L, U, stepped or courtyard plan it would put walls where
    there are none and fail setbacks the building does not breach.
    """
    from shapely.geometry import Polygon
    from shapely.ops import unary_union

    ground = min(doc["floors"], key=lambda f: f["level"])
    t = max((w["thicknessM"] for w in ground["walls"] if w["kind"] == "EXTERIOR"), default=0.0) / 2
    shapes = [Polygon([(p["x"], p["y"]) for p in s["polygon"]]) for s in ground["spaces"] if len(s["polygon"]) >= 3]
    footprint = unary_union([g if g.is_valid else g.buffer(0) for g in shapes])
    if footprint.is_empty:
        return Polygon()
    return footprint.buffer(t, join_style="mitre") if t > 0 else footprint


def validate_geometry(doc: dict, applicability: ApplicabilityResult, *, parking_spaces: int | None = None) -> ValidationReport:
    """Validate a ``bm-geometry/3.0`` document (as a dict). Pure and deterministic."""
    from shapely.geometry import LineString, Polygon

    checks: list[RuleCheck] = []
    areas = doc["areas"]
    site = doc.get("site")
    levels = doc["levels"]

    # ---- site-level
    land = areas.get("landAreaM2")
    area_basis = "gross external area (outer wall face); the rule's area definition is not yet reviewed"
    checks.append(_check(applicability.get("MIN_PLOT_AREA"), "site", land, "confirmed parcel area",
                         unmodelled="Parcel area unknown (no confirmed site)."))
    checks.append(_check(applicability.get("PLOT_COVERAGE_MAX"), "building", areas.get("coveragePercent"),
                         f"ground-floor {area_basis} / land area × 100",
                         review_if_pass="" if areas.get("regulatoryAreaDefinitionReviewed") else
                         "Confirm which area the rule counts.", unmodelled="Coverage needs a confirmed site."))
    checks.append(_check(applicability.get("FLOOR_AREA_RATIO_MAX"), "building", areas.get("floorAreaRatio"),
                         f"total {area_basis} / land area",
                         review_if_pass="" if areas.get("regulatoryAreaDefinitionReviewed") else
                         "Confirm which area the rule counts.", unmodelled="FAR needs a confirmed site."))
    checks.append(_check(applicability.get("FLOOR_COUNT_MAX"), "building", float(len(levels)), "storeys in the plan"))

    # Height: only from supplied design heights; defaults are never used for a legal comparison.
    height_res = applicability.get("BUILDING_HEIGHT_MAX")
    roof = doc["roof"]
    supplied = all(lv["source"] == "DESIGN_INPUT" for lv in levels) and roof["source"] == "DESIGN_INPUT"
    height = None
    if supplied and levels:
        top = max(levels, key=lambda lv: lv["level"])
        height = top["finishedFloorLevelM"] + top["floorToFloorM"] + roof["parapetM"]
    checks.append(_check(height_res, "building", height, "plinth + storeys × floor-to-floor + parapet (design inputs)",
                         review_if_pass="The regulation's height datum must be confirmed by a reviewer.",
                         unmodelled="Floor heights are design defaults; supply design heights to evaluate height."))

    # Setbacks: distance from the building outline to each parcel edge of the matching role.
    if site:
        outline = _outline(doc)
        ring = [(p["x"], p["y"]) for p in site["parcel"]]
        for edge in site["edges"]:
            role = edge["role"]
            if role == "UNKNOWN":
                continue
            res = applicability.get({"FRONT": "SETBACK_FRONT", "REAR": "SETBACK_REAR", "SIDE": "SETBACK_SIDE"}[role])
            a, b = ring[edge["index"]], ring[(edge["index"] + 1) % len(ring)]
            dist = LineString([a, b]).distance(outline)
            checks.append(_check(res, f"edge:{edge['index']}", dist,
                                 "shortest distance from outer wall face to the boundary edge"))
        if any(e["role"] == "UNKNOWN" for e in site["edges"]):
            checks.append(RuleCheck("SETBACK_ANY", "site", "REVIEW_REQUIRED", None, None, None, None,
                                    "parcel edge roles", note="Some parcel edges have no confirmed role."))

    # ---- room-level minimums (centreline polygon basis) and stairs
    for floor in doc["floors"]:
        for space in floor["spaces"]:
            x0, y0, x1, y1 = _bbox(space["polygon"])
            if space["category"] == "ROOM":
                area_res = applicability.roomResolutions.get(("MIN_ROOM_AREA", space["type"]))
                width_res = applicability.roomResolutions.get(("MIN_ROOM_WIDTH", space["type"]))
                if area_res is not None:
                    checks.append(_check(area_res, space["id"], space["polygonAreaM2"], "room area to wall centrelines"))
                if width_res is not None:
                    checks.append(_check(width_res, space["id"], min(x1 - x0, y1 - y0), "shorter room side to wall centrelines"))
            elif space["category"] == "STAIR":
                checks.append(_check(applicability.get("MIN_STAIR_WIDTH"), space["id"], min(x1 - x0, y1 - y0),
                                     "stair compartment width to wall centrelines (flight width not modelled)",
                                     review_if_pass="Flight and landing widths need professional confirmation."))

    # ---- parking (counted only when the plan models it)
    checks.append(_check(applicability.get("MIN_PARKING_SPACES"), "site",
                         float(parking_spaces) if parking_spaces is not None else None, "modelled parking spaces",
                         unmodelled="Parking is not modelled in this plan."))

    counts = {o: sum(1 for c in checks if c.outcome == o)
              for o in ("PASS", "FAIL", "REVIEW_REQUIRED", "INSUFFICIENT_EVIDENCE", "NOT_APPLICABLE")}
    if counts["FAIL"]:
        overall = "FAILURES_FOUND"
    elif counts["REVIEW_REQUIRED"]:
        overall = "REVIEW_REQUIRED"
    elif counts["PASS"]:
        overall = "NO_FAILURES_IN_EVALUATED_RULES"
    else:
        overall = "NOTHING_EVALUATED"
    synthetic = any(c.synthetic for c in checks if c.synthetic is not None)
    notices = ["Preliminary calculation only; not a building approval or a statement of compliance."]
    if synthetic:
        notices.append("Evaluated with synthetic test rules; not real regulatory evidence.")
    return ValidationReport(VALIDATOR_VERSION, tuple(checks), counts, overall, synthetic, tuple(notices))


def report_document(report: ValidationReport) -> dict:
    return {
        "schemaVersion": "captain-regulation-validation/3",
        "validatorVersion": report.validatorVersion,
        "overall": report.overall,
        "counts": report.counts,
        "syntheticEvidence": report.syntheticEvidence,
        "notices": list(report.notices),
        "checks": [c.__dict__ for c in report.checks],
    }
