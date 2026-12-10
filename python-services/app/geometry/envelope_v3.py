"""Regulation-driven buildable envelope (V3 Module 07).

Inputs are the confirmed metric parcel, a role for every exterior edge, optional road centrelines and
declared exclusion zones, and the output of the V3 applicability resolver. The parcel polygon itself is
used throughout; no rectangle or bounding-box simplification is made.

Outcomes
--------
* ``FEASIBLE``: every *required* category (setback per present edge role, plot coverage, FAR) is
  established by an applicable reviewed rule, the envelope is non-empty, and any requested programme fits.
  This means "feasible against the evaluated rules", never compliance or approval. Categories that were
  not evaluated are listed in ``notEvaluated``.
* ``INFEASIBLE``: an established constraint is definitely violated (empty envelope, plot below a minimum
  area, programme above an established capacity).
* ``REVIEW_REQUIRED``: anything is unresolved, conflicting, missing, or needs a reviewer's judgement.

No legal value is ever defaulted. Design inputs (floor-to-floor height, plinth) are only used when the
caller supplies them, and are reported as design inputs.
"""

from __future__ import annotations

from dataclasses import dataclass, field
from math import floor, isfinite
from typing import Literal

from shapely import union_all
from shapely.geometry import LineString, MultiPolygon, Polygon
from shapely.geometry.base import BaseGeometry

from app.geometry.footprint.parcel import ValidatedParcel
from app.geometry.footprint.setbacks import QUADRANT_SEGMENTS, FootprintError, build_footprint
from app.regulations.v3.applicability import ApplicabilityResult, CategoryResolution

POLICY_VERSION = "bm-envelope/3.0"
AREA_EPS_M2 = 1e-6

EdgeRole = Literal["FRONT", "REAR", "SIDE", "UNKNOWN"]
EnvelopeStatus = Literal["FEASIBLE", "INFEASIBLE", "REVIEW_REQUIRED"]
ROLE_CATEGORY = {"FRONT": "SETBACK_FRONT", "REAR": "SETBACK_REAR", "SIDE": "SETBACK_SIDE"}
REQUIRED_CAPACITY = ("PLOT_COVERAGE_MAX", "FLOOR_AREA_RATIO_MAX")
OPTIONAL_CATEGORIES = ("ROAD_RESERVATION", "BUILDING_HEIGHT_MAX", "FLOOR_COUNT_MAX", "MIN_PLOT_AREA")

MESSAGES = {
    "PARCEL_INVALID": "The confirmed parcel is not a valid simple polygon.",
    "EDGE_ROLES_INCOMPLETE": "Every parcel edge needs a confirmed role (front, rear or side).",
    "EDGE_ROLE_UNRESOLVED": "One or more parcel edges have no confirmed role; setbacks cannot be placed.",
    "SETBACK_NOT_ESTABLISHED": "A setback needed for a parcel edge is not established by an applicable reviewed rule.",
    "CAPACITY_NOT_ESTABLISHED": "Plot coverage or floor area ratio is not established by an applicable reviewed rule.",
    "RULE_UNRESOLVED": "A reviewed rule may apply but required project facts are not established.",
    "RULE_CONFLICT": "Applicable reviewed rules disagree; a reviewer must resolve the conflict.",
    "ROAD_CENTRELINE_NOT_ESTABLISHED": "A road reservation applies but the road centreline is not established.",
    "FLOOR_HEIGHT_NOT_ESTABLISHED": "A height limit applies but floor-to-floor height has not been supplied as a design input.",
    "HEIGHT_DATUM_REVIEW": "Height is estimated from storeys; the regulation's measurement datum needs professional confirmation.",
    "ENVELOPE_EMPTY": "The applicable constraints leave no buildable area.",
    "ENVELOPE_DISCONNECTED": "The buildable envelope is split into separate parts; a reviewer must choose how to use it.",
    "PLOT_BELOW_MINIMUM": "The parcel is smaller than the minimum plot area of an applicable rule.",
    "FOOTPRINT_EXCEEDS_CAPACITY": "The requested ground-floor gross area exceeds the established footprint capacity.",
    "GFA_EXCEEDS_CAPACITY": "The requested total gross floor area exceeds the established floor area ratio capacity.",
    "FLOORS_EXCEED_CAPACITY": "The requested number of floors exceeds an established limit.",
    "RULE_EXCEPTIONS_REVIEW": "An applicable rule has exceptions that require professional review.",
    "CATEGORY_NOT_EVALUATED": "Some categories were not evaluated because no reviewed rule applies.",
    "SYNTHETIC_REGULATORY_EVIDENCE": "Evaluated with synthetic test rules only; not real regulatory evidence.",
    "PRELIMINARY_NOT_APPROVAL": "Preliminary planning calculation only; not a building approval.",
}


@dataclass(frozen=True)
class Exclusion:
    kind: Literal["EASEMENT", "NO_BUILD_ZONE", "ACCESS_RESTRICTION"]
    polygon: tuple[tuple[float, float], ...]
    provenance: Literal["USER_DECLARED", "SURVEY_EXTRACTED", "PROFESSIONALLY_VERIFIED"]
    label: str = ""


@dataclass(frozen=True)
class RequestedProgramme:
    groundGrossM2: float | None = None
    totalGrossM2: float | None = None
    floors: int | None = None
    floorToFloorM: float | None = None  # design input, never a legal value
    plinthM: float | None = None  # design input
    parapetM: float | None = None  # design input


@dataclass(frozen=True)
class EnvelopeInput:
    parcel: tuple[tuple[float, float], ...]
    edgeRoles: tuple[EdgeRole, ...]
    applicability: ApplicabilityResult
    roadCentrelines: tuple[tuple[tuple[float, float], ...], ...] = ()
    exclusions: tuple[Exclusion, ...] = ()
    programme: RequestedProgramme | None = None


@dataclass(frozen=True)
class ConstraintEvidence:
    category: str
    status: str  # APPLIED | NOT_EVALUATED | UNRESOLVED | CONFLICT | VIOLATED | SATISFIED | DESIGN_INPUT_MISSING
    ruleId: str | None = None
    ruleVersion: int | None = None
    value: float | None = None
    unit: str | None = None
    synthetic: bool | None = None
    sourceDocument: str | None = None
    sourcePage: int | None = None
    edges: tuple[int, ...] = ()
    effect: str = ""


@dataclass(frozen=True)
class EnvelopeResult:
    status: EnvelopeStatus
    policyVersion: str
    landAreaM2: float | None
    envelopeParts: tuple[tuple[tuple[float, float], ...], ...]
    envelopeAreaM2: float | None
    maxFootprintM2: float | None
    maxGrossFloorAreaM2: float | None
    maxFloors: int | None
    evidence: tuple[ConstraintEvidence, ...]
    diagnostics: tuple[str, ...]
    notEvaluated: tuple[str, ...] = ()
    syntheticEvidence: bool = False
    messages: dict[str, str] = field(default_factory=dict)


def _evidence(res: CategoryResolution, status: str, *, edges: tuple[int, ...] = (), effect: str = "") -> ConstraintEvidence:
    rule = res.rule
    return ConstraintEvidence(
        category=res.category,
        status=status,
        ruleId=rule.ruleId if rule else None,
        ruleVersion=rule.version if rule else None,
        value=rule.value if rule else None,
        unit=rule.unit if rule else None,
        synthetic=rule.synthetic if rule else None,
        sourceDocument=rule.source.documentId if rule else None,
        sourcePage=rule.source.pdfPage if rule else None,
        edges=edges,
        effect=effect or res.message,
    )


def _parts(geom: BaseGeometry) -> list[Polygon]:
    if geom.is_empty:
        return []
    if isinstance(geom, Polygon):
        return [geom]
    if isinstance(geom, MultiPolygon):
        return [g for g in geom.geoms if g.area > AREA_EPS_M2]
    return [g for g in getattr(geom, "geoms", []) if isinstance(g, Polygon) and g.area > AREA_EPS_M2]


def compute_envelope(data: EnvelopeInput) -> EnvelopeResult:
    diagnostics: list[str] = []
    evidence: list[ConstraintEvidence] = []
    not_evaluated: list[str] = []
    review = False
    infeasible = False
    app = data.applicability

    def add(code: str) -> None:
        if code not in diagnostics:
            diagnostics.append(code)

    def finish(status: EnvelopeStatus, *, land=None, parts=(), env_area=None, max_fp=None, max_gfa=None,
               max_floors=None) -> EnvelopeResult:
        synthetic = any(e.synthetic for e in evidence if e.synthetic is not None)
        if synthetic:
            add("SYNTHETIC_REGULATORY_EVIDENCE")
        add("PRELIMINARY_NOT_APPROVAL")
        return EnvelopeResult(
            status=status, policyVersion=POLICY_VERSION, landAreaM2=land,
            envelopeParts=tuple(tuple((round(x, 6), round(y, 6)) for x, y in p.exterior.coords) for p in parts),
            envelopeAreaM2=env_area, maxFootprintM2=max_fp, maxGrossFloorAreaM2=max_gfa, maxFloors=max_floors,
            evidence=tuple(evidence), diagnostics=tuple(diagnostics), notEvaluated=tuple(not_evaluated),
            syntheticEvidence=synthetic, messages={c: MESSAGES[c] for c in diagnostics},
        )

    # ---- parcel
    pts = list(data.parcel)
    if len(pts) >= 2 and pts[0] == pts[-1]:
        pts = pts[:-1]
    if len(pts) < 3 or not all(isfinite(c) for p in pts for c in p):
        add("PARCEL_INVALID")
        return finish("REVIEW_REQUIRED")
    polygon = Polygon(pts)
    if not polygon.is_valid or polygon.area <= AREA_EPS_M2:
        add("PARCEL_INVALID")
        return finish("REVIEW_REQUIRED")
    # Edge i runs from pts[i] to pts[i+1] in the caller's order, whatever the winding; roles follow it.
    land_area = polygon.area
    ring = pts + [pts[0]]
    edges = tuple(LineString([ring[i], ring[i + 1]]) for i in range(len(pts)))

    if len(data.edgeRoles) != len(edges):
        add("EDGE_ROLES_INCOMPLETE")
        return finish("REVIEW_REQUIRED", land=land_area)

    # ---- generic category bookkeeping
    def judge(res: CategoryResolution, *, required: bool) -> bool:
        """Record unresolved/conflict/missing evidence. Returns True when the rule is usable."""
        nonlocal review
        if res.status == "APPLICABLE":
            if res.requiresProfessionalReview:
                add("RULE_EXCEPTIONS_REVIEW")
                review = True
            return True
        if res.status == "UNRESOLVED":
            evidence.append(_evidence(res, "UNRESOLVED", effect=f"Missing facts: {', '.join(res.missingFacts)}"))
            add("RULE_UNRESOLVED")
            review = True
        elif res.status == "CONFLICT":
            ids = ", ".join(f"{r.ruleId} v{r.version}" for r in res.candidates)
            evidence.append(_evidence(res, "CONFLICT", effect=f"Conflicting rules: {ids}"))
            add("RULE_CONFLICT")
            review = True
        elif res.status == "INSUFFICIENT_EVIDENCE":
            evidence.append(_evidence(res, "NOT_EVALUATED"))
            not_evaluated.append(res.category)
            if required:
                review = True
            else:
                add("CATEGORY_NOT_EVALUATED")
        else:  # NOT_APPLICABLE
            evidence.append(_evidence(res, "NOT_EVALUATED", effect="Not applicable by explicit project fact."))
        return False

    # ---- minimum plot area
    min_plot = app.get("MIN_PLOT_AREA")
    if judge(min_plot, required=False):
        ok = land_area + AREA_EPS_M2 >= min_plot.rule.value
        evidence.append(_evidence(min_plot, "SATISFIED" if ok else "VIOLATED",
                                  effect=f"Land area {land_area:.2f} m² vs minimum {min_plot.rule.value:g} m²."))
        if not ok:
            add("PLOT_BELOW_MINIMUM")
            infeasible = True

    # ---- setbacks by edge role
    distances: list[float | None] = []
    if "UNKNOWN" in data.edgeRoles:
        add("EDGE_ROLE_UNRESOLVED")
        review = True
    for role in ("FRONT", "REAR", "SIDE"):
        idx = tuple(i for i, r in enumerate(data.edgeRoles) if r == role)
        if not idx:
            continue
        res = app.get(ROLE_CATEGORY[role])
        if judge(res, required=True):
            evidence.append(_evidence(res, "APPLIED", edges=idx,
                                      effect=f"{res.rule.value:g} m from edges {', '.join(str(i) for i in idx)}."))
        else:
            add("SETBACK_NOT_ESTABLISHED")
    for role in data.edgeRoles:
        res = app.get(ROLE_CATEGORY[role]) if role in ROLE_CATEGORY else None
        distances.append(res.rule.value if res is not None and res.status == "APPLICABLE" else None)

    # ---- capacity rules
    coverage = app.get("PLOT_COVERAGE_MAX")
    far = app.get("FLOOR_AREA_RATIO_MAX")
    coverage_ok = judge(coverage, required=True)
    far_ok = judge(far, required=True)
    if not (coverage_ok and far_ok):
        add("CAPACITY_NOT_ESTABLISHED")

    # ---- geometric envelope: only when every edge distance is established
    parts: list[Polygon] = []
    env_area: float | None = None
    if all(d is not None for d in distances):
        try:
            bounds = build_footprint(ValidatedParcel(None, polygon, edges), tuple(distances))  # type: ignore[arg-type]
            region: BaseGeometry = bounds.candidate
        except FootprintError as error:
            region = Polygon()
            if str(error) == "FOOTPRINT_DISCONNECTED":
                # Recompute without the connectivity requirement so the reviewer can see the parts.
                cuts = [e.buffer(d, quad_segs=QUADRANT_SEGMENTS) for e, d in zip(edges, distances) if d]
                region = polygon.difference(union_all(cuts)) if cuts else polygon
        # Road reservation
        road = app.get("ROAD_RESERVATION")
        if judge(road, required=False):
            if not data.roadCentrelines:
                evidence.append(_evidence(road, "UNRESOLVED", effect="Road centreline not established."))
                add("ROAD_CENTRELINE_NOT_ESTABLISHED")
                review = True
            else:
                band = union_all([LineString(c).buffer(road.rule.value, quad_segs=QUADRANT_SEGMENTS)
                                  for c in data.roadCentrelines])
                removed = region.intersection(band).area
                region = region.difference(band)
                evidence.append(_evidence(road, "APPLIED",
                                          effect=f"{road.rule.value:g} m reservation from road centreline; "
                                                 f"{removed:.2f} m² removed."))
        # Declared exclusions (not regulatory rules: facts with provenance)
        for ex in data.exclusions:
            zone = Polygon(ex.polygon)
            if zone.is_valid and zone.area > AREA_EPS_M2:
                removed = region.intersection(zone).area
                region = region.difference(zone)
                evidence.append(ConstraintEvidence(
                    category=ex.kind, status="APPLIED",
                    effect=f"{ex.label or ex.kind} ({ex.provenance.lower().replace('_', ' ')}): {removed:.2f} m² removed.",
                ))
                if ex.provenance == "USER_DECLARED":
                    review = True
        parts = sorted(_parts(region), key=lambda p: -p.area)
        env_area = sum(p.area for p in parts)
        if not parts:
            add("ENVELOPE_EMPTY")
            infeasible = True
        elif len(parts) > 1:
            add("ENVELOPE_DISCONNECTED")
            review = True
    else:
        # The ROAD_RESERVATION category is still reported even without a geometric envelope.
        judge(app.get("ROAD_RESERVATION"), required=False)

    # ---- capacities
    max_fp: float | None = None
    max_gfa: float | None = None
    if coverage_ok:
        cap = coverage.rule.value / 100.0 * land_area
        max_fp = min(cap, env_area) if env_area is not None else None
        evidence.append(_evidence(coverage, "APPLIED", effect=f"{coverage.rule.value:g}% × {land_area:.2f} m² = {cap:.2f} m²."))
    if far_ok:
        max_gfa = far.rule.value * land_area
        evidence.append(_evidence(far, "APPLIED", effect=f"{far.rule.value:g} × {land_area:.2f} m² = {max_gfa:.2f} m²."))

    max_floors: int | None = None
    fc = app.get("FLOOR_COUNT_MAX")
    if judge(fc, required=False):
        max_floors = int(fc.rule.value)
        evidence.append(_evidence(fc, "APPLIED", effect=f"At most {max_floors} floors."))

    prog = data.programme
    height = app.get("BUILDING_HEIGHT_MAX")
    if judge(height, required=False):
        f2f = prog.floorToFloorM if prog else None
        if f2f is None or f2f <= 0:
            evidence.append(_evidence(height, "DESIGN_INPUT_MISSING", effect="Floor-to-floor height not supplied."))
            add("FLOOR_HEIGHT_NOT_ESTABLISHED")
            review = True
        else:
            extra = (prog.plinthM or 0.0) + (prog.parapetM or 0.0)
            by_height = floor((height.rule.value - extra) / f2f + 1e-9)
            max_floors = by_height if max_floors is None else min(max_floors, by_height)
            evidence.append(_evidence(height, "APPLIED",
                                      effect=f"{height.rule.value:g} m limit; floor-to-floor {f2f:g} m (design input) "
                                             f"→ at most {by_height} floors before datum review."))
            add("HEIGHT_DATUM_REVIEW")
            review = True

    # ---- programme check (only against established capacities)
    if prog is not None:
        if prog.groundGrossM2 is not None and max_fp is not None and prog.groundGrossM2 - max_fp > AREA_EPS_M2:
            add("FOOTPRINT_EXCEEDS_CAPACITY")
            infeasible = True
        if prog.totalGrossM2 is not None and max_gfa is not None and prog.totalGrossM2 - max_gfa > AREA_EPS_M2:
            add("GFA_EXCEEDS_CAPACITY")
            infeasible = True
        if prog.floors is not None and max_floors is not None and prog.floors > max_floors:
            add("FLOORS_EXCEED_CAPACITY")
            infeasible = True

    if any(d is None for d in distances) or not (coverage_ok and far_ok):
        review = True
    status: EnvelopeStatus = "INFEASIBLE" if infeasible else ("REVIEW_REQUIRED" if review else "FEASIBLE")
    return finish(status, land=land_area, parts=parts, env_area=env_area, max_fp=max_fp, max_gfa=max_gfa,
                  max_floors=max_floors)
