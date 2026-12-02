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


def evaluate_envelope_request(req: EnvelopeEvaluationRequestV3) -> dict:
    return envelope_document(evaluate_envelope(req.land, req.site, req.regulation, req.design, req.floors), req.site)


# ------------------------------------------------------------------------------------------------ generation
def run_generation_v3(run: GenerationRunRequestV3) -> dict:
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
    try:
        validate_confirmed_parcel(
            ConfirmedMetricParcel(projectId=request.projectId, landRevisionId=request.landRevisionId, land=request.land),
            request.projectId, request.landRevisionId,
        )
    except ParcelError as error:
        code = str(error)
        return _failure(request, "UNSUPPORTED" if code.endswith("_UNSUPPORTED") else "INFEASIBLE", code)

    floors = request.floorCount
    applicability = resolve_v3(request.land, run.regulation, floors, tuple(s.roomType for s in request.roomProgram.rooms))
    env = evaluate_envelope(request.land, run.site, run.regulation, run.design, floors, applicability)
    if env.status == "INFEASIBLE":
        blocking = [c for c in env.diagnostics if c in (
            "ENVELOPE_EMPTY", "PLOT_BELOW_MINIMUM", "FLOORS_EXCEED_CAPACITY", "FOOTPRINT_EXCEEDS_CAPACITY",
            "GFA_EXCEEDS_CAPACITY")]
        return _failure(request, "INFEASIBLE", blocking[0] if blocking else env.diagnostics[0])
    if not env.envelopeParts:
        return _failure(request, "NEEDS_REVIEW", decisive_review_code(env.diagnostics))
    if len(env.envelopeParts) > 1:
        return _failure(request, "NEEDS_REVIEW", "ENVELOPE_DISCONNECTED")

    slots = list(request.roomProgram.rooms)
    if any(getattr(s, "floorLevel", 0) >= floors for s in slots):
        return _failure(request, "INFEASIBLE", "UPPER_FLOOR_LAYOUT_UNSATISFIABLE")

    ring = _exterior(request.land)
    parcel = Polygon(ring)
    frontage = front_frontage(parcel, ring, tuple(run.site.edgeRoles))
    k = quarter_turns_towards_road(frontage.outwardNormal) if frontage else 0
    buildable = turn_geometry(Polygon(env.envelopeParts[0]), k)

    revision = (request.projectId, request.landRevisionId, request.requirementsRevisionId)

    def id_factory(strategy: str):
        plan_id = _id(*revision, request.seed, ARCH_ALGORITHM_VERSION, strategy)
        return lambda *parts: str(_id(plan_id, *parts))

    defaults = DesignDefaults()
    result = generate_concepts(slots=slots, buildable=buildable, defaults=defaults, id_factory=id_factory)
    if result.failure is not None:
        outcome = "INFEASIBLE" if result.failure in _ARCH_INFEASIBLE else "NEEDS_REVIEW"
        return _failure(request, outcome, result.failure)

    kept = []
    capacity_failures: list[str] = []
    for concept in result.concepts:
        concept.floors = turn_floors(concept.floors, (4 - k) % 4)
        metrics = plan_metrics({"floors": concept.floors})
        if env.maxFootprintM2 is not None and metrics.footprintM2 - env.maxFootprintM2 > 1e-6:
            capacity_failures.append("FOOTPRINT_EXCEEDS_CAPACITY")
            continue
        if env.maxGrossFloorAreaM2 is not None and metrics.grossFloorAreaM2 - env.maxGrossFloorAreaM2 > 1e-6:
            capacity_failures.append("GFA_EXCEEDS_CAPACITY")
            continue
        report, layout = validate_concept(request, concept.floors, run, applicability, slots)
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
        if frontage is not None:
            facing = entrance_facing(concept.floors, frontage.outwardNormal, defaults.exteriorWallM)
            if facing is False:
                concept.warnings.append("ENTRANCE_NOT_ROAD_FACING")
        kept.append(concept)
    if not kept:
        return _failure(request, "INFEASIBLE", capacity_failures[0] if capacity_failures else "GENERATION_FAILED")
    if len(kept) < len(result.concepts):
        # Dropping concepts must not be hidden; fewer than three is honest insufficient diversity.
        return _failure(request, "NEEDS_REVIEW", "INSUFFICIENT_DIVERSITY")

    extra: list[tuple[str, str | None]] = []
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
    return _architectural_document(request, float(parcel.area), kept, slots, None, tuple(extra),
                                   rule_set_version=applied_rule_set_version(env))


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

    spaces = run.design.parkingSpaces or 0
    outline, entrance = _ground_outline_and_entrance(floors_doc)
    layout = plan_site_access(_exterior(request.land), tuple(run.site.edgeRoles), outline, entrance, spaces)
    elements = [SiteElement(kind="PARKING_BAY", polygon=[Pt(x=x, y=y) for x, y in bay], source="DESIGN_DEFAULT")
                for bay in layout.bays]
    if layout.path:
        elements.append(SiteElement(kind="PEDESTRIAN_PATH", polygon=[Pt(x=x, y=y) for x, y in layout.path], source="DESIGN_DEFAULT"))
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


def validate_regulation_request(req: RegulationValidationRequestV3) -> dict:
    from app.geometry.contract_v3 import verify
    from app.regulations.v3.validation import report_document, validate_geometry

    if req.geometry.get("schemaVersion") != "bm-geometry/3.0" or not verify(req.geometry):
        raise ValueError("geometry must be an intact bm-geometry/3.0 document")
    room_types = tuple(s["type"] for f in req.geometry["floors"] for s in f["spaces"] if s["category"] == "ROOM")
    applicability = resolve_v3(req.land, req.regulation, len(req.geometry["levels"]), room_types)
    return report_document(validate_geometry(req.geometry, applicability, parking_spaces=req.parkingSpaces)) | {
        "geometryIntegrityHash": req.geometry["integrityHash"]}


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
