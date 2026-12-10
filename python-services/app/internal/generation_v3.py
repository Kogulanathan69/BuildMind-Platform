"""V3 regulation-driven generation (Modules 01, 05, 07, 10 integration).

``captain-generation-run/3`` adds the confirmed site context (north bearing, boundary provenance, a role per
parcel edge, road centrelines, declared exclusions), approved ``bm-rule/3.0`` rules with the project facts
needed to resolve them, and optional design inputs (floor heights). The pipeline is:

    parcel → applicability (V3 resolver) → buildable envelope V3 → road-facing generation → capacity check

The legacy ``regulatoryEvidence`` block of the input is not used for setbacks on this path; V3 rules are.
Real (non-synthetic) rules cannot be activated here: the activation flag is fixed to False while STEP 8B /
G06 is on hold, so the server refuses such rules even if a caller tries to send them as authorised.
"""

from __future__ import annotations

import json
import logging
import time
from datetime import date
from math import hypot
from typing import Annotated, Literal

from pydantic import Field, StrictBool

from app.architecture.site_orientation import (
    angular_error_deg,
    entrance_facing,
    front_frontage,
    quarter_turns_towards_road,
    turn_floors,
    turn_geometry,
)
from app.geometry.envelope_v3 import (
    MESSAGES as ENVELOPE_MESSAGES,
    EnvelopeInput,
    EnvelopeResult,
    Exclusion,
    RequestedProgramme,
    compute_envelope,
)
from app.geometry.footprint.contracts import ContractModel, CoordinatePoint, MetricLand
from app.geometry.footprint.parcel import ConfirmedMetricParcel, ParcelError, validate_confirmed_parcel
from app.internal.generation import ExtendedGenerationInput
from app.architecture.requirements_v3 import RequirementsV3
from app.regulations.v3 import ApprovedRule, ProjectContext, authoritative_rules, resolve_applicability

EdgeRoleV3 = Literal["FRONT", "REAR", "SIDE", "UNKNOWN"]
Provenance = Literal["USER_ESTIMATED", "MAP_DERIVED", "SURVEY_EXTRACTED", "PROFESSIONALLY_VERIFIED"]
Text = Annotated[str, Field(min_length=1, max_length=200)]


class ExclusionV3(ContractModel):
    kind: Literal["EASEMENT", "NO_BUILD_ZONE", "ACCESS_RESTRICTION"]
    polygon: list[CoordinatePoint] = Field(min_length=3, max_length=512)
    provenance: Literal["USER_DECLARED", "SURVEY_EXTRACTED", "PROFESSIONALLY_VERIFIED"]
    label: str = Field(default="", max_length=120)


class SiteContextV3(ContractModel):
    northBearingDeg: float | None = Field(default=None, ge=0, lt=360, allow_inf_nan=False)
    boundaryProvenance: Provenance
    edgeRoles: list[EdgeRoleV3] = Field(min_length=3, max_length=128)
    roadCentrelines: list[list[CoordinatePoint]] = Field(default_factory=list, max_length=8)
    exclusions: list[ExclusionV3] = Field(default_factory=list, max_length=32)
    # Boundary sides a survey shows a gate on (evidence only, not legal access). Optional; none when not supplied.
    gateEdges: list[int] | None = Field(default=None, max_length=128)


class RegulationContextV3(ContractModel):
    jurisdictionId: Text | None = None
    onDate: date
    zone: Text | None = None
    buildingUse: Text | None = None
    buildingType: Text | None = None
    roadClass: Text | None = None
    rules: list[ApprovedRule] = Field(default_factory=list, max_length=500)
    # Hold: STEP 8B / G06. The only accepted value is False.
    realRuleActivationAuthorised: Literal[False] = False


class DesignInputsV3(ContractModel):
    floorToFloorM: float | None = Field(default=None, gt=2.0, le=6.0, allow_inf_nan=False)
    plinthM: float | None = Field(default=None, ge=0, le=3.0, allow_inf_nan=False)
    parapetM: float | None = Field(default=None, ge=0, le=3.0, allow_inf_nan=False)
    parkingSpaces: int | None = Field(default=None, ge=0, le=10)  # customer requirement (site parking bays)


class EnvelopeEvaluationRequestV3(ContractModel):
    schemaVersion: Literal["captain-envelope-evaluate/3"]
    projectId: Annotated[str, Field(min_length=1, max_length=64)]
    landRevisionId: Annotated[str, Field(min_length=1, max_length=64)]
    land: MetricLand
    site: SiteContextV3
    regulation: RegulationContextV3
    design: DesignInputsV3 = DesignInputsV3()
    floors: int | None = Field(default=None, ge=1, le=3)


class GenerationRunRequestV3(ContractModel):
    schemaVersion: Literal["captain-generation-run/3"]
    input: ExtendedGenerationInput
    site: SiteContextV3
    regulation: RegulationContextV3
    design: DesignInputsV3 = DesignInputsV3()
    syntheticReviewedSetbacks: StrictBool = False  # ignored on V3 (kept for envelope symmetry with v1/v2)
    requirements: RequirementsV3 | None = None  # bm-requirements/3.0 (WP01); None = programme only
    correlationId: str | None = None  # echoed in the v3 block so one run can be followed across the stack
    timeLimitSeconds: float | None = None  # wall-clock budget; exceeding it ends the run as GENERATION_TIMEOUT


# Most decisive first: the reason a customer must resolve before anything else can be evaluated.
REVIEW_PRIORITY = (
    "PARCEL_INVALID", "EDGE_ROLES_INCOMPLETE", "RULE_UNRESOLVED", "RULE_CONFLICT", "EDGE_ROLE_UNRESOLVED",
    "SETBACK_NOT_ESTABLISHED", "CAPACITY_NOT_ESTABLISHED", "ROAD_CENTRELINE_NOT_ESTABLISHED",
    "ENVELOPE_DISCONNECTED", "FLOOR_HEIGHT_NOT_ESTABLISHED", "RULE_EXCEPTIONS_REVIEW", "HEIGHT_DATUM_REVIEW",
    "CATEGORY_NOT_EVALUATED",
)


def decisive_review_code(diagnostics: tuple[str, ...]) -> str:
    for code in REVIEW_PRIORITY:
        if code in diagnostics:
            return code
    return "REGULATION_REVIEW_REQUIRED"


# ------------------------------------------------------------------------------------------------ helpers
def _exterior(land) -> list[tuple[float, float]]:
    pts = [(p.x, p.y) for p in land.boundary.exterior]
    return pts[:-1] if pts and pts[0] == pts[-1] else pts


def resolve_v3(land, regulation: RegulationContextV3, floors: int | None, room_types: tuple[str, ...] = ()):
    """Authoritative rules (8B hold enforced) resolved against the confirmed project facts."""
    from shapely.geometry import Polygon

    ring = _exterior(land)
    usable, _refused = authoritative_rules(regulation.rules, real_rule_activation_authorised=False)
    ctx = ProjectContext(
        jurisdictionId=regulation.jurisdictionId, onDate=regulation.onDate, zone=regulation.zone,
        buildingUse=regulation.buildingUse, buildingType=regulation.buildingType, roadClass=regulation.roadClass,
        floors=floors, plotAreaM2=Polygon(ring).area if len(ring) >= 3 else None,
    )
    return resolve_applicability(usable, ctx, room_types=tuple(sorted(set(room_types))))


def site_model(land, site: SiteContextV3):
    """Contract V3 site block from the confirmed land and site context (None when roles do not match edges)."""
    from shapely.geometry import Polygon

    from app.geometry.contract_v3 import Pt, Site, SiteEdge

    ring = _exterior(land)
    if len(site.edgeRoles) != len(ring):
        return None
    return Site(
        parcel=[Pt(x=x, y=y) for x, y in ring],
        edges=[SiteEdge(index=i, role=role, lengthM=round(hypot(ring[(i + 1) % len(ring)][0] - ring[i][0],
                                                                ring[(i + 1) % len(ring)][1] - ring[i][1]), 6))
               for i, role in enumerate(site.edgeRoles)],
        northBearingDeg=site.northBearingDeg,
        northReference="GRID" if site.northBearingDeg is not None else None,
        boundaryProvenance=site.boundaryProvenance,
        landAreaM2=round(Polygon(ring).area, 6),
    )


def evaluate_envelope(land, site: SiteContextV3, regulation: RegulationContextV3, design: DesignInputsV3,
                      floors: int | None, applicability=None) -> EnvelopeResult:
    ring = _exterior(land)
    applicability = applicability or resolve_v3(land, regulation, floors)
    return compute_envelope(EnvelopeInput(
        parcel=tuple(ring),
        edgeRoles=tuple(site.edgeRoles),
        applicability=applicability,
        roadCentrelines=tuple(tuple((p.x, p.y) for p in line) for line in site.roadCentrelines if len(line) >= 2),
        exclusions=tuple(Exclusion(e.kind, tuple((p.x, p.y) for p in e.polygon), e.provenance, e.label)
                         for e in site.exclusions),
        programme=RequestedProgramme(floors=floors, floorToFloorM=design.floorToFloorM, plinthM=design.plinthM,
                                     parapetM=design.parapetM),
    ))


def envelope_document(result: EnvelopeResult, site: SiteContextV3) -> dict:
    return {
        "schemaVersion": "captain-envelope-result/3",
        "status": result.status,
        "policyVersion": result.policyVersion,
        "landAreaM2": result.landAreaM2,
        "envelope": [[{"x": x, "y": y} for x, y in part] for part in result.envelopeParts],
        "envelopeAreaM2": result.envelopeAreaM2,
        "maxFootprintM2": result.maxFootprintM2,
        "maxGrossFloorAreaM2": result.maxGrossFloorAreaM2,
        "maxFloors": result.maxFloors,
        "evidence": [e.__dict__ | {"edges": list(e.edges)} for e in result.evidence],
        "diagnostics": [{"code": c, "message": result.messages[c]} for c in result.diagnostics],
        "notEvaluated": list(result.notEvaluated),
        "syntheticEvidence": result.syntheticEvidence,
        "site": {
            "northBearingDeg": site.northBearingDeg,
            "northEstablished": site.northBearingDeg is not None,
            "boundaryProvenance": site.boundaryProvenance,
            "legallyCertifiedBoundary": site.boundaryProvenance == "PROFESSIONALLY_VERIFIED",
            "edgeRoles": list(site.edgeRoles),
        },
    }


def envelope_layers(land: MetricLand, site: SiteContextV3, result: EnvelopeResult) -> dict:
    """Drawable geometry for the customer's envelope view (WP06).

    Every layer is the geometry the envelope was actually computed from — the confirmed parcel, the edges with
    the role the customer confirmed, the band each applied setback removed, the declared exclusions and the
    resulting envelope. Nothing is a representative rectangle: an unestablished constraint produces no band at
    all, and is listed under ``missing`` instead.
    """
    from shapely.geometry import LineString, Polygon

    ring = _exterior(land)
    parcel = Polygon(ring)
    closed = [*ring, ring[0]]
    edges = []
    for index in range(len(ring)):
        a, b = closed[index], closed[index + 1]
        role = site.edgeRoles[index] if index < len(site.edgeRoles) else "UNKNOWN"
        edges.append({"index": index, "role": role,
                      "start": {"x": a[0], "y": a[1]}, "end": {"x": b[0], "y": b[1]},
                      "lengthM": round(LineString([a, b]).length, 3)})
    setbacks = []
    for item in result.evidence:
        if item.status != "APPLIED" or item.value is None or not str(item.category).startswith("SETBACK"):
            continue
        for index in item.edges:
            if index >= len(ring):
                continue
            a, b = closed[index], closed[index + 1]
            band = LineString([a, b]).buffer(item.value, single_sided=False).intersection(parcel)
            if band.is_empty:
                continue
            for part in (band.geoms if band.geom_type == "MultiPolygon" else [band]):
                setbacks.append({
                    "category": item.category, "edgeIndex": index, "distanceM": item.value,
                    "unit": item.unit, "ruleId": item.ruleId, "ruleVersion": item.ruleVersion,
                    "synthetic": item.synthetic,
                    "polygon": [{"x": round(x, 4), "y": round(y, 4)} for x, y in part.exterior.coords[:-1]],
                })
    restricted = [{"kind": ex.kind, "label": ex.label, "provenance": ex.provenance,
                   "polygon": [{"x": p.x, "y": p.y} for p in ex.polygon]}
                  for ex in site.exclusions]
    return {
        "parcel": [{"x": x, "y": y} for x, y in ring],
        "edges": edges,
        "setbacks": setbacks,
        "restrictedAreas": restricted,
        "envelope": [[{"x": x, "y": y} for x, y in part] for part in result.envelopeParts],
        # What could not be drawn because it is not established. Named, never approximated.
        "missing": sorted({e.category for e in result.evidence
                           if e.status in ("NOT_EVALUATED", "UNRESOLVED", "DESIGN_INPUT_MISSING", "CONFLICT")}),
    }


def evaluate_envelope_request(req: EnvelopeEvaluationRequestV3) -> dict:
    result = evaluate_envelope(req.land, req.site, req.regulation, req.design, req.floors)
    document = envelope_document(result, req.site)
    document["layers"] = envelope_layers(req.land, req.site, result)
    return document


# ------------------------------------------------------------------------------------------------ generation
class StageTimer:
    """Wall-clock milliseconds per generation stage (WP11). Measured, never estimated; empty when nothing ran."""

    __slots__ = ("_started", "stages")

    def __init__(self) -> None:
        self.stages: dict[str, float] = {}
        self._started = time.monotonic()

    def mark(self, stage: str) -> None:
        now = time.monotonic()
        self.stages[stage] = round((now - self._started) * 1000, 3)
        self._started = now

    def document(self) -> dict:
        return {"unit": "ms", "stages": dict(self.stages),
                "totalMs": round(sum(self.stages.values()), 3)} if self.stages else {"unit": "ms", "stages": {}, "totalMs": 0.0}


def run_generation_v3(run: GenerationRunRequestV3, cancelled=None) -> dict:
    """Run V3 generation and answer with the versioned V3 response contract whatever happens (WP08 / BL-18).

    Every execution path — early validation, envelope, requirements, engine, post-validation, dependency failure,
    timeout, cancellation and internal error — returns the same document shape with the V3 engine version, a
    stable reason code, its category and a message that is safe to show a customer.
    """
    timings = StageTimer()
    try:
        return _run_generation_v3(run, cancelled, timings)
    except Exception as error:   # never leak a stack trace or a half-built document to the caller
        logging.getLogger(__name__).exception("V3 generation failed")
        document = _v3_unavailable(run.input, "INTERNAL_ERROR", type(error).__name__)
        return _with_v3(document, run, None, (), status="INTERNAL_ERROR", code="INTERNAL_ERROR")


def _run_generation_v3(run: GenerationRunRequestV3, cancelled=None, timings: "StageTimer | None" = None) -> dict:
    from shapely.geometry import Polygon

    from app.architecture.assessment import plan_metrics
    from app.architecture.engine import generate_concepts
    from app.architecture.program import DesignDefaults
    from app.internal.generation import (
        _ARCH_INFEASIBLE,
        ARCH_ALGORITHM_VERSION,
        _architectural_document,
        _failure,
        _id,
    )

    request = run.input
    timings = timings or StageTimer()
    try:
        validate_confirmed_parcel(
            ConfirmedMetricParcel(projectId=request.projectId, landRevisionId=request.landRevisionId, land=request.land),
            request.projectId, request.landRevisionId,
        )
    except ParcelError as error:
        code = str(error)
        outcome = "UNSUPPORTED" if code.endswith("_UNSUPPORTED") else "INFEASIBLE"
        return _with_v3(_failure(request, outcome, code), run, None, (), status=outcome, code=code, timings=timings)

    timings.mark("parcel")
    floors = request.floorCount
    applicability = resolve_v3(request.land, run.regulation, floors, tuple(s.roomType for s in request.roomProgram.rooms))
    timings.mark("ruleApplicability")
    env = evaluate_envelope(request.land, run.site, run.regulation, run.design, floors, applicability)
    timings.mark("envelope")
    if env.status == "INFEASIBLE":
        blocking = [c for c in env.diagnostics if c in (
            "ENVELOPE_EMPTY", "PLOT_BELOW_MINIMUM", "FLOORS_EXCEED_CAPACITY", "FOOTPRINT_EXCEEDS_CAPACITY",
            "GFA_EXCEEDS_CAPACITY")]
        code = blocking[0] if blocking else env.diagnostics[0]
        return _with_v3(_failure(request, "INFEASIBLE", code), run, None, (), status="INFEASIBLE", code=code,
                        evidence=env.status, timings=timings)
    if not env.envelopeParts:
        code = decisive_review_code(env.diagnostics)
        return _with_v3(_failure(request, "NEEDS_REVIEW", code), run, None, (), status="NEEDS_REVIEW", code=code,
                        evidence=env.status, timings=timings)
    if len(env.envelopeParts) > 1:
        return _with_v3(_failure(request, "NEEDS_REVIEW", "ENVELOPE_DISCONNECTED"), run, None, (),
                        status="NEEDS_REVIEW", code="ENVELOPE_DISCONNECTED", evidence=env.status, timings=timings)

    slots = list(request.roomProgram.rooms)
    if any(getattr(s, "floorLevel", 0) >= floors for s in slots):
        return _with_v3(_failure(request, "INFEASIBLE", "UPPER_FLOOR_LAYOUT_UNSATISFIABLE"), run, None, (),
                        status="INFEASIBLE", code="UPPER_FLOOR_LAYOUT_UNSATISFIABLE", evidence=env.status, timings=timings)

    from app.geometry.planning_frame import STORED_PLACES, planning_angles, turn_points, turn_ring

    ring = _exterior(request.land)
    roles = tuple(run.site.edgeRoles)
    parcel = Polygon(ring)

    def planning_frame(angle: float):
        local = turn_ring(ring, -angle) if angle else ring
        frontage = front_frontage(Polygon(local), local, roles)
        k = quarter_turns_towards_road(frontage.outwardNormal) if frontage else 0
        part = env.envelopeParts[0]
        envelope = Polygon(turn_ring(part, -angle) if angle else part)
        if angle:
            envelope = envelope.buffer(-0.001, join_style="mitre")  # turning back never leaves the real envelope
        return frontage, k, turn_geometry(envelope, k)

    angles = planning_angles(ring, roles)

    revision = (request.projectId, request.landRevisionId, request.requirementsRevisionId)

    def id_factory(strategy: str):
        plan_id = _id(*revision, request.seed, ARCH_ALGORITHM_VERSION, strategy)
        return lambda *parts: str(_id(plan_id, *parts))

    from dataclasses import replace

    from app.architecture.engine import ALL_STRATEGIES
    from app.architecture.requirements_v3 import detect_conflicts, engine_preferences

    from app.architecture.requirements_v3 import resolve_slot_free

    req, slot_free_conflicts = resolve_slot_free(run.requirements, slots)
    conflicts = slot_free_conflicts + (detect_conflicts(req, slots, floors, env.maxGrossFloorAreaM2, run.design.plinthM) if req else [])
    blocking = [c for c in conflicts if c["severity"] == "BLOCKING"]
    if blocking:
        from app.internal.generation import _diagnostic

        failure = _failure(request, "NEEDS_REVIEW", "REQUIREMENTS_CONFLICT",
                           [_diagnostic("REQUIREMENTS_CONFLICT", "CRITICAL", "; ".join(c["message"] for c in blocking))])
        return _with_v3(failure, run, None, conflicts, status="NEEDS_REVIEW", code="REQUIREMENTS_CONFLICT",
                        evidence=env.status, timings=timings)
    if req is not None and run.design.parkingSpaces is None and req.parkingSpaces is not None:
        run = run.model_copy(update={"design": run.design.model_copy(update={"parkingSpaces": req.parkingSpaces})})

    defaults = DesignDefaults()
    if req is not None and req.accessibility.minDoorWidthM:
        defaults = replace(defaults, minDoorWidthM=req.accessibility.minDoorWidthM)
    prefs = engine_preferences(req, ALL_STRATEGIES)
    deadline = time.monotonic() + run.timeLimitSeconds if run.timeLimitSeconds else None
    timed_out = False

    def stop() -> bool:
        nonlocal timed_out
        if deadline is not None and time.monotonic() > deadline:
            timed_out = True
            return True
        return bool(cancelled and cancelled())

    timings.mark("requirements")
    # Square to the road first; the other directions are tried only when nothing fits that way.
    angle = angles[0]
    frontage = k = None
    result = None
    for candidate_angle in angles:
        candidate_frontage, candidate_k, buildable = planning_frame(candidate_angle)
        attempt = generate_concepts(slots=slots, buildable=buildable, defaults=defaults, id_factory=id_factory,
                                    preferences=prefs, cancelled=stop)
        if result is None or attempt.ranked:
            angle, frontage, k, result = candidate_angle, candidate_frontage, candidate_k, attempt
        if attempt.ranked or stop():
            break
    # The checks below also work square-on: land and site are turned with the plan (distances do not change).
    local_request, local_run = request, run
    if angle:
        local_request = request.model_copy(update={"land": MetricLand.model_validate(
            turn_points(request.land.model_dump(mode="json"), -angle))})
    timings.mark("architecturalGeneration")
    if not result.ranked:
        code = result.failure or "GENERATION_FAILED"
        if code == "GENERATION_CANCELLED" and timed_out:
            code = "GENERATION_TIMEOUT"
        if code in ("GENERATION_TIMEOUT", "GENERATION_CANCELLED"):
            status = "TIMEOUT" if code == "GENERATION_TIMEOUT" else "CANCELLED"
            return _with_v3(_v3_unavailable(request, code), run, result, conflicts, status=status, code=code,
                            evidence=env.status, timings=timings)
        outcome = "INFEASIBLE" if code in _ARCH_INFEASIBLE else "NEEDS_REVIEW"
        return _with_v3(_failure(request, outcome, code), run, result, conflicts, status=outcome, code=code,
                        evidence=env.status, timings=timings)

    accepted = []
    capacity_failures: list[str] = []
    for concept in result.ranked:
        concept.floors = turn_floors(concept.floors, (4 - k) % 4)
        concept.courtyards = _turn_rings(concept.courtyards, (4 - k) % 4)
        metrics = plan_metrics({"floors": concept.floors})
        if env.maxFootprintM2 is not None and metrics.footprintM2 - env.maxFootprintM2 > 1e-6:
            capacity_failures.append("FOOTPRINT_EXCEEDS_CAPACITY")
            continue
        if env.maxGrossFloorAreaM2 is not None and metrics.grossFloorAreaM2 - env.maxGrossFloorAreaM2 > 1e-6:
            capacity_failures.append("GFA_EXCEEDS_CAPACITY")
            continue
        report, layout = validate_concept(local_request, concept.floors, local_run, applicability, slots)
        if report.overall == "FAILURES_FOUND":
            failed = next(c for c in report.checks if c.outcome == "FAIL")
            capacity_failures.append(f"REGULATION_CHECK_FAILED_{failed.category}")
            continue
        if report.counts["REVIEW_REQUIRED"]:
            concept.warnings.append("REGULATION_CHECKS_REVIEW_REQUIRED")
        if report.counts["INSUFFICIENT_EVIDENCE"]:
            concept.warnings.append("REGULATION_CHECKS_INSUFFICIENT_EVIDENCE")
        if run.design.parkingSpaces:
            concept.warnings.extend(c for c in layout.diagnostics if c != "SITE_ACCESS_DESIGN_DEFAULTS")
            concept.warnings.append("SITE_ACCESS_DESIGN_DEFAULTS")
        facing = None
        if frontage is not None:
            facing = entrance_facing(concept.floors, frontage.outwardNormal, defaults.exteriorWallM)
            if facing is False:
                concept.warnings.append("ENTRANCE_NOT_ROAD_FACING")
        local_north = None if run.site.northBearingDeg is None else (run.site.northBearingDeg + angle) % 360.0
        extras = assess_v3(concept, req, layout, facing, env, local_north)
        if extras["unmetMandatory"]:
            capacity_failures.append("MANDATORY_REQUIREMENT_NOT_MET_" + extras["unmetMandatory"][0])
            continue
        accepted.append((concept, extras))
    chosen = select_v3(accepted, prefs.preferredFootprints)
    if not chosen:
        # No valid candidate at all is the only failure; one or two valid layouts are returned as they are.
        code = capacity_failures[0] if capacity_failures else "GENERATION_FAILED"
        from app.internal.generation import _diagnostic

        outcome = "INFEASIBLE" if code in _ARCH_INFEASIBLE or code.endswith("_EXCEEDS_CAPACITY") else "NEEDS_REVIEW"
        failure = _failure(request, outcome, code, [_diagnostic(code, "CRITICAL", None)])
        return _with_v3(failure, run, result, conflicts, status=outcome, code=code, feasible=0,
                        rejected_after=capacity_failures, evidence=env.status, timings=timings)
    kept = [c for c, _ in chosen]
    if angle:
        for concept in kept:
            concept.floors = turn_points(concept.floors, angle, STORED_PLACES)
            concept.courtyards = [turn_ring(r, angle, STORED_PLACES) for r in concept.courtyards or []]

    extra: list[tuple[str, str | None]] = []
    if len(chosen) < 3:
        extra.append(("FEWER_ALTERNATIVES_AVAILABLE",
                      f"Only {len(chosen)} distinct valid layout(s) fit this land and programme."))
    review_codes = [c for c in env.diagnostics if c not in ("SYNTHETIC_REGULATORY_EVIDENCE",)]
    for code in review_codes:
        extra.append((code, ENVELOPE_MESSAGES[code]))
    if frontage is None:
        extra.append(("ROAD_FRONTAGE_NOT_ESTABLISHED",
                      "No parcel edge is confirmed as road frontage; entrance orientation is not road-aware."))
    elif angular_error_deg(frontage.outwardNormal, k) > 1.0:
        extra.append(("FRONTAGE_ORIENTATION_APPROXIMATED",
                      "The road frontage is not parallel to the land frame; the plan is oriented to the nearest axis."))
    if run.site.northBearingDeg is None:
        extra.append(("NORTH_NOT_ESTABLISHED", "North bearing is not confirmed; drawings cannot show a north arrow."))
    if run.site.boundaryProvenance != "PROFESSIONALLY_VERIFIED":
        extra.append(("BOUNDARY_NOT_SURVEY_VERIFIED",
                      "The parcel boundary is not professionally verified; it is not a certified survey boundary."))
    for c in conflicts:
        extra.append(("REQUIREMENTS_" + c["code"], c["message"]))
    _apply_role_names(kept, req)
    document = _architectural_document(request, float(parcel.area), kept, slots, None, tuple(extra),
                                       rule_set_version=applied_rule_set_version(env),
                                       algorithm_version=V3_ALGORITHM_VERSION)
    if document.get("outcome") != "SUCCESS":
        code = document.get("reasonCode") or "GENERATION_FAILED"
        return _with_v3(document, run, result, conflicts, status=document.get("outcome") or "NEEDS_REVIEW", code=code,
                        feasible=len(accepted), rejected_after=capacity_failures, evidence=env.status, timings=timings)
    alternatives = []
    from app.geometry.furniture_v3 import validate_furniture

    for alt, (concept, extras) in zip(document["alternatives"], chosen):
        geometry_v3 = build_geometry_v3(request, alt["geometry"], concept, run, env)
        extras = dict(extras)
        extras["furnitureValidation"] = validate_furniture(geometry_v3)
        from app.architecture.site_layout import validate_site_access

        extras["siteAccessValidation"] = validate_site_access(geometry_v3)
        from app.architecture.slots_v3 import validate_slots

        extras["slotValidation"] = validate_slots(geometry_v3, slots, req)
        extras["regulationValidation"] = _regulation_evidence(request.land, run.regulation, geometry_v3, run.design.parkingSpaces)
        extras["quality"] = _furniture_adjusted(extras["quality"], extras["furnitureValidation"])
        alternatives.append({"alternativeId": alt["alternativeId"], "planId": alt["geometry"]["planId"],
                             "strategy": concept.strategy, "footprint": concept.footprint,
                             "courtyards": [[{"x": x, "y": y} for x, y in ring] for ring in concept.courtyards],
                             "slotOfSpace": dict(sorted(concept.slot_of_room.items())),
                             **{k: v for k, v in extras.items() if k != "unmetMandatory"},
                             "geometryV3": geometry_v3})
    return _with_v3(document, run, result, conflicts, status="SUCCESS", code=None, feasible=len(accepted),
                    rejected_after=capacity_failures, alternatives=alternatives, evidence=env.status, timings=timings)


V3_ALGORITHM_VERSION = "bm-architectural-engine/3"  # explicit engine reporting: never the V2 string on this path
V3_ENGINE = {"engineVersion": "v3", "architecturalEngine": "bm-architectural-engine/3",
             "strategies": list(__import__("app.architecture.engine", fromlist=["ALL_STRATEGIES"]).ALL_STRATEGIES)}

# ---------------------------------------------------------------- WP08 / BL-18: one response contract, every path
V3_RESULT_CONTRACT = "bm-generation-result/3"

# Stable reason code -> (category, message that is safe to show a customer). Categories are the failure classes of
# the directive; every V3 execution path ends in exactly one of them, including the early returns.
_CATEGORY_MESSAGES = {
    "SUCCESS": "Architectural alternatives were generated for this land and programme.",
    "PARTIAL": "Fewer alternatives than requested could be generated for this land and programme.",
    "REQUIREMENTS_INFEASIBLE": "The requirements cannot all be satisfied together; resolve the conflicts and try again.",
    "LAND_INSUFFICIENT": "The buildable land is not large enough for this programme.",
    "EVIDENCE_MISSING": "Regulatory information needed for this site is not established, so nothing is assumed.",
    "PARCEL_INVALID": "The confirmed parcel geometry cannot be used for generation.",
    "SITE_CONTEXT_INVALID": "The site context (road frontage, edge roles or orientation) is incomplete.",
    "REQUIREMENTS_INVALID": "The requirements could not be read as a valid programme.",
    "STRATEGY_UNSUPPORTED": "No supported architectural strategy fits this programme.",
    "GEOMETRY_INVALID": "The generated geometry did not pass validation, so it was discarded.",
    "DEPENDENCY_UNAVAILABLE": "A service this generation depends on is unavailable.",
    "TIMEOUT": "Generation took longer than the time allowed and was stopped.",
    "CANCELLED": "Generation was cancelled.",
    "UNAUTHORIZED": "This generation request is not authorised.",
    "INTERNAL": "Generation could not be completed because of an internal error.",
}
_CODE_CATEGORY = {
    "REQUIREMENTS_CONFLICT": "REQUIREMENTS_INFEASIBLE",
    "BUILDABLE_AREA_INSUFFICIENT": "LAND_INSUFFICIENT", "ENVELOPE_EMPTY": "LAND_INSUFFICIENT",
    "PLOT_BELOW_MINIMUM": "LAND_INSUFFICIENT", "FOOTPRINT_EXCEEDS_CAPACITY": "LAND_INSUFFICIENT",
    "GFA_EXCEEDS_CAPACITY": "LAND_INSUFFICIENT", "FLOORS_EXCEED_CAPACITY": "LAND_INSUFFICIENT",
    "ROOM_PROGRAM_SIZE_UNSUPPORTED": "LAND_INSUFFICIENT",
    "SETBACK_NOT_ESTABLISHED": "EVIDENCE_MISSING", "RULE_UNRESOLVED": "EVIDENCE_MISSING",
    "RULE_CONFLICT": "EVIDENCE_MISSING", "CAPACITY_NOT_ESTABLISHED": "EVIDENCE_MISSING",
    "ROAD_CENTRELINE_NOT_ESTABLISHED": "EVIDENCE_MISSING", "FLOOR_HEIGHT_NOT_ESTABLISHED": "EVIDENCE_MISSING",
    "RULE_EXCEPTIONS_REVIEW": "EVIDENCE_MISSING", "HEIGHT_DATUM_REVIEW": "EVIDENCE_MISSING",
    "CATEGORY_NOT_EVALUATED": "EVIDENCE_MISSING",
    "PARCEL_INVALID": "PARCEL_INVALID", "POLYGON_INVALID": "PARCEL_INVALID",
    "PARCEL_COMPLEXITY_UNSUPPORTED": "PARCEL_INVALID", "PARCEL_PRECISION_UNSUPPORTED": "PARCEL_INVALID",
    "INPUT_REVISION_MISMATCH": "PARCEL_INVALID",
    "EDGE_ROLES_INCOMPLETE": "SITE_CONTEXT_INVALID", "EDGE_ROLE_UNRESOLVED": "SITE_CONTEXT_INVALID",
    "ENVELOPE_DISCONNECTED": "SITE_CONTEXT_INVALID",
    "UPPER_FLOOR_LAYOUT_UNSATISFIABLE": "STRATEGY_UNSUPPORTED", "UPPER_FLOOR_NOT_SUPPORTED": "STRATEGY_UNSUPPORTED",
    "INSUFFICIENT_DIVERSITY": "STRATEGY_UNSUPPORTED", "GENERATION_FAILED": "STRATEGY_UNSUPPORTED",
    "GENERATION_TIMEOUT": "TIMEOUT", "GENERATION_CANCELLED": "CANCELLED",
    "GENERATION_UNAVAILABLE": "DEPENDENCY_UNAVAILABLE", "DEPENDENCY_UNAVAILABLE": "DEPENDENCY_UNAVAILABLE",
    "UNAUTHORIZED": "UNAUTHORIZED", "INTERNAL_ERROR": "INTERNAL",
}


def v3_category(code: str | None) -> str:
    """Category of a V3 reason code. Unknown codes are classified by their shape, never silently called success."""
    if not code:
        return "SUCCESS"
    if code in _CODE_CATEGORY:
        return _CODE_CATEGORY[code]
    if code.startswith("REGULATION_CHECK_FAILED"):
        return "EVIDENCE_MISSING"
    if code.startswith("MANDATORY_REQUIREMENT_NOT_MET") or code.startswith("REQUIREMENTS_"):
        return "REQUIREMENTS_INFEASIBLE"
    if code.startswith("COURTYARD_") or code.startswith("L_SHAPE_") or code.startswith("STAIR_") \
            or code.startswith("STRATEGY_"):
        return "STRATEGY_UNSUPPORTED"
    if code.endswith("_UNSUPPORTED"):
        return "STRATEGY_UNSUPPORTED"
    if code.startswith("ENVELOPE_") or code.startswith("WALL_") or code.startswith("ROOM_"):
        return "GEOMETRY_INVALID"
    return "INTERNAL"


def _v3_block(run: GenerationRunRequestV3 | None, *, status: str, code: str | None, result=None, conflicts=(),
              feasible: int = 0, rejected_after=(), alternatives=None, evidence: str | None = None) -> dict:
    category = "SUCCESS" if status == "SUCCESS" else ("PARTIAL" if status == "PARTIAL" else v3_category(code))
    block = {
        "contractVersion": V3_RESULT_CONTRACT,
        "engine": V3_ENGINE,
        "status": status,
        "reasonCode": code,
        "reasonCategory": category,
        "customerMessage": _CATEGORY_MESSAGES[category],
        "requirementsConflicts": list(conflicts),
        "feasibleDistinctConcepts": feasible,
        "rejectedStrategies": dict(result.rejected) if result is not None else {},
        "rejectedAfterValidation": list(rejected_after),
        "evidenceStatus": evidence,
        "correlationId": run.correlationId if run is not None else None,
        # Measured wall-clock per stage (WP11). Empty when the run ended before any stage completed.
        "timings": {"unit": "ms", "stages": {}, "totalMs": 0.0},
    }
    block["alternatives"] = list(alternatives) if alternatives is not None else []
    return block


def _v3_unavailable(request, code: str, detail: str | None = None) -> dict:
    """An UNAVAILABLE envelope keeps the V2 invariant reasonCode=GENERATION_UNAVAILABLE; the precise V3 code
    (timeout, cancellation, internal error) is carried by the diagnostics and by the v3 block."""
    from app.internal.generation import _diagnostic, _failure

    return _failure(request, "UNAVAILABLE", code, [_diagnostic(code, "CRITICAL", detail)])


def _with_v3(document: dict, run, result, conflicts, *, status: str, code: str | None, feasible: int = 0,
             rejected_after=(), alternatives=None, evidence: str | None = None, timings=None) -> dict:
    """Every V3 response — success, partial or failure — leaves through here, with the V3 engine version."""
    document = dict(document)
    document["algorithmVersion"] = V3_ALGORITHM_VERSION
    if isinstance(document.get("alternatives"), list):
        document["alternatives"] = [{**a, "algorithmVersion": V3_ALGORITHM_VERSION} for a in document["alternatives"]]
    document["v3"] = _v3_block(run, status=status, code=code, result=result, conflicts=conflicts, feasible=feasible,
                               rejected_after=rejected_after, alternatives=alternatives, evidence=evidence)
    if timings is not None:
        document["v3"]["timings"] = timings.document()
    return document


def _turn_rings(rings, quarter_turns: int):
    if not rings or quarter_turns % 4 == 0:
        return rings
    from app.architecture.site_orientation import turn_point

    return [[turn_point(quarter_turns, x, y) for x, y in ring] for ring in rings]


def assess_v3(concept, req, layout, facing, env, north_bearing_deg=None) -> dict:
    from shapely.geometry import Polygon

    from app.architecture.quality_v3 import score
    from app.architecture.requirements_v3 import evaluate, satisfaction_score, unmet_mandatory

    results = evaluate(req, concept.floors, footprint=concept.footprint, gross_m2=concept.grossM2,
                       slot_of_room=concept.slot_of_room, parking_bays=len(layout.bays) if layout else None)
    env_area = sum(Polygon(p).area for p in env.envelopeParts) if env.envelopeParts else None
    quality = score(concept.floors, furniture_missing=concept.furniture_missing,
                    furniture_required=concept.furniture_required, requirements_score=satisfaction_score(results),
                    entrance_road_facing=facing, envelope_area_m2=env_area, footprint=concept.footprint,
                    north_bearing_deg=north_bearing_deg)
    return {"quality": quality, "requirements": results, "unmetMandatory": unmet_mandatory(results)}


def _furniture_adjusted(quality: dict, furniture: dict) -> dict:
    """Unresolved furniture conflicts lower furnitureUsability (WP04: invalid arrangements affect quality)."""

    n = len(furniture["issues"])
    if not n:
        return quality
    criteria = []
    for c in quality["criteria"]:
        if c["criterion"] == "furnitureUsability":
            c = {**c, "score": round(max(0.0, c["score"] - min(0.6, 0.1 * n)), 4),
                 "explanation": c["explanation"] + f" {n} unresolved furniture/clearance conflict(s) flagged."}
        criteria.append(c)
    total = round(sum(c["weight"] * c["score"] for c in criteria), 4)
    return {**quality, "criteria": criteria, "total": total}


def select_v3(accepted, preferred: tuple[str, ...]):
    """Up to three concepts: the preferred footprint first, then compact / balanced / spacious, then by quality."""
    from app.architecture.engine import choose_three

    ranked = sorted(accepted, key=lambda ce: (ce[0].footprint not in preferred, -ce[1]["quality"]["total"], ce[0].strategy))
    return choose_three(ranked, preferred, lambda ce: (ce[0].strategy, ce[0].footprint, ce[1]["quality"]["total"]))


def _apply_role_names(concepts, req) -> None:
    if req is None:
        return
    from app.architecture.requirements_v3 import ROLE_LABELS

    roles = {r.slotId: r.role for r in req.rooms if r.role}
    for concept in concepts:
        for floor in concept.floors:
            for room in floor["rooms"]:
                role = roles.get(concept.slot_of_room.get(room["id"], ""))
                if role:
                    same = [r for f in concept.floors for r in f["rooms"]
                            if roles.get(concept.slot_of_room.get(r["id"], "")) == role]
                    room["name"] = ROLE_LABELS[role] + (f" {same.index(room) + 1}" if len(same) > 1 else "")


def build_geometry_v3(request, geometry: dict, concept, run, env) -> dict:
    """Authoritative bm-geometry document for an accepted concept (site, envelope, site elements, courtyards)."""
    from app.geometry.contract_v3 import Envelope, Pt, upgrade_v01

    elements, _layout = plan_site_elements(request, concept.floors, run)
    envelope = Envelope(parts=[[Pt(x=x, y=y) for x, y in part] for part in env.envelopeParts], status=env.status,
                        policyVersion=env.policyVersion, ruleSetVersion=applied_rule_set_version(env),
                        syntheticEvidence=env.syntheticEvidence)
    design = {k: v for k, v in run.design.model_dump().items() if v is not None and k != "parkingSpaces"}
    doc = upgrade_v01(geometry, algorithm_version="bm-architectural-engine/3", site=site_model(request.land, run.site),
                      envelope=envelope, design=design, site_elements=elements, courtyards=concept.courtyards,
                      footprint=concept.footprint, furniture_set="v3", slot_of_room=concept.slot_of_room)
    return json.loads(doc.model_dump_json())


def applied_rule_set_version(env: EnvelopeResult) -> str:
    """Deterministic identity of the exact rule versions the envelope applied (synthetic marked)."""
    import hashlib

    keys = sorted({(e.ruleId, e.ruleVersion, bool(e.synthetic)) for e in env.evidence if e.ruleId and e.status == "APPLIED"})
    digest = hashlib.sha256(repr(keys).encode()).hexdigest()[:16]
    prefix = "synthetic" if env.syntheticEvidence else "reviewed"
    return f"bm-rule/3.0:{prefix}:{digest}"


def _ground_outline_and_entrance(floors_doc: list[dict]):
    from shapely.geometry import Polygon

    ground = min(floors_doc, key=lambda f: f["level"])
    pts = [(p["x"], p["y"]) for r in ground["rooms"] for p in r["polygon"]]
    x0, y0 = min(x for x, _ in pts), min(y for _, y in pts)
    x1, y1 = max(x for x, _ in pts), max(y for _, y in pts)
    t = max((w["thickness"] for w in ground["walls"]), default=0.0) / 2
    outline = Polygon([(x0 - t, y0 - t), (x1 + t, y0 - t), (x1 + t, y1 + t), (x0 - t, y1 + t)])
    owners: dict[str, int] = {}
    for r in ground["rooms"]:
        for wid in r["wallIds"]:
            owners[wid] = owners.get(wid, 0) + 1
    walls = {w["id"]: w for w in ground["walls"]}
    entrance = None
    for o in ground["openings"]:
        if o["type"] == "door" and owners.get(o["wallId"], 0) == 1:
            w = walls[o["wallId"]]
            (sx, sy), (ex, ey) = (w["start"]["x"], w["start"]["y"]), (w["end"]["x"], w["end"]["y"])
            length = ((ex - sx) ** 2 + (ey - sy) ** 2) ** 0.5 or 1.0
            m = (o["offset"] + o["width"] / 2) / length
            px, py = sx + (ex - sx) * m, sy + (ey - sy) * m
            # step out past the outer wall face so the path starts outside the building
            cx, cy = outline.centroid.x, outline.centroid.y
            if abs(sy - ey) < 1e-9:
                entrance = (px, py + (t + 0.05) * (1 if py > cy else -1))
            else:
                entrance = (px + (t + 0.05) * (1 if px > cx else -1), py)
            break
    return outline, entrance


def plan_site_elements(request, floors_doc: list[dict], run: "GenerationRunRequestV3"):
    from app.architecture.site_layout import plan_site_access
    from app.geometry.contract_v3 import Pt, SiteElement

    from app.geometry.planning_frame import STORED_PLACES, plan_angle, turn_points, turn_ring

    spaces = run.design.parkingSpaces or 0
    angle = plan_angle(floors_doc)
    land_ring = _exterior(request.land)
    if angle:
        floors_doc, land_ring = turn_points(floors_doc, -angle), turn_ring(land_ring, -angle)
    outline, entrance = _ground_outline_and_entrance(floors_doc)
    layout = plan_site_access(land_ring, tuple(run.site.edgeRoles), outline, entrance, spaces,
                               tuple(g for g in (run.site.gateEdges or ()) if 0 <= g < len(land_ring)))
    elements = [SiteElement(kind="PARKING_BAY", polygon=[Pt(x=x, y=y) for x, y in bay], source="DESIGN_DEFAULT")
                for bay in layout.bays]
    if layout.path:
        elements.append(SiteElement(kind="PEDESTRIAN_PATH", polygon=[Pt(x=x, y=y) for x, y in layout.path], source="DESIGN_DEFAULT"))
    for drive in layout.driveways:
        elements.append(SiteElement(kind="DRIVEWAY", polygon=[Pt(x=x, y=y) for x, y in drive], source="DESIGN_DEFAULT"))
    if angle:
        elements = [SiteElement(**turn_points(e.model_dump(mode="json"), angle, STORED_PLACES)) for e in elements]
    return elements, layout


def validate_concept(request, floors_doc: list[dict], run: "GenerationRunRequestV3", applicability, slots):
    from app.geometry.contract_v3 import upgrade_v01
    from app.regulations.v3.validation import validate_geometry

    geometry = {"projectId": str(request.projectId), "planId": "00000000-0000-4000-8000-000000000000",
                "landRevisionId": str(request.landRevisionId), "requirementsRevisionId": str(request.requirementsRevisionId),
                "coordinateSystem": request.land.coordinateSystem.model_dump(mode="json"), "floors": floors_doc}
    design = {k: v for k, v in run.design.model_dump().items() if v is not None and k != "parkingSpaces"}
    elements, layout = plan_site_elements(request, floors_doc, run)
    doc = upgrade_v01(geometry, site=site_model(request.land, run.site), design=design, site_elements=elements)
    bays = len(layout.bays)
    parking = bays if run.design.parkingSpaces is not None else (sum(1 for s in slots if s.roomType == "garage") or None)
    report = validate_geometry(json.loads(doc.model_dump_json()), applicability, parking_spaces=parking)
    return report, layout


class RegulationValidationRequestV3(ContractModel):
    """Validate an authoritative bm-geometry/3.0 document (e.g. an edited revision) against V3 rules."""

    schemaVersion: Literal["captain-regulation-validate/3"]
    geometry: dict
    land: MetricLand
    regulation: RegulationContextV3
    parkingSpaces: int | None = Field(default=None, ge=0, le=100)


def _regulation_evidence(land, regulation, geometry: dict, parking_spaces) -> dict:
    """Per-rule evidence for one generated alternative, bound to its integrity hash (same path as the validate route)."""
    from app.regulations.v3.validation import report_document, validate_geometry

    room_types = tuple(s["type"] for f in geometry["floors"] for s in f["spaces"] if s["category"] == "ROOM")
    applicability = resolve_v3(land, regulation, len(geometry["levels"]), room_types)
    return report_document(validate_geometry(geometry, applicability, parking_spaces=parking_spaces)) | {
        "geometryIntegrityHash": geometry["integrityHash"]}


def validate_regulation_request(req: RegulationValidationRequestV3) -> dict:
    from app.geometry.contract_v3 import verify

    if req.geometry.get("schemaVersion") not in ("bm-geometry/3.0", "bm-geometry/3.1") or not verify(req.geometry):
        raise ValueError("geometry must be an intact bm-geometry/3.x document")
    return _regulation_evidence(req.land, req.regulation, req.geometry, req.parkingSpaces)


# ------------------------------------------------------------------------------------------------ contract V3 route
class GeometryUpgradeRequestV3(ContractModel):
    """Read-side upgrade of a stored 0.1-draft revision to bm-geometry/3.0 (no persistence, no migration)."""

    schemaVersion: Literal["captain-geometry-upgrade/3"]
    geometry: dict
    revision: int = Field(default=1, ge=1, le=100_000)
    parentIntegrityHash: Annotated[str, Field(pattern=r"^sha256:[0-9a-f]{64}$")] | None = None
    sourceGeometryHash: Annotated[str, Field(max_length=80)] | None = None
    algorithmVersion: Annotated[str, Field(max_length=120)] | None = None
    land: MetricLand | None = None
    site: SiteContextV3 | None = None
    design: DesignInputsV3 = DesignInputsV3()


def upgrade_geometry_request(req: GeometryUpgradeRequestV3) -> dict:
    from app.geometry.contract_v3 import upgrade_v01

    site = site_model(req.land, req.site) if req.land is not None and req.site is not None else None
    doc = upgrade_v01(
        req.geometry, revision=req.revision, parent_integrity_hash=req.parentIntegrityHash,
        source_geometry_hash=req.sourceGeometryHash, algorithm_version=req.algorithmVersion, site=site,
        design={k: v for k, v in req.design.model_dump().items() if v is not None and k != "parkingSpaces"},
    )
    return json.loads(doc.model_dump_json())
