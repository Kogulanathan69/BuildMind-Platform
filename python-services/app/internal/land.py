"""Captain land-boundary validation and pre-design feasibility over existing M2/M6 validators."""
from math import fsum
from typing import Literal

from pydantic import Field, StrictBool, StrictInt, ValidationError

from app.geometry.footprint.area import AreaAssumptions
from app.geometry.footprint.contracts import ContractModel, MetricLand, NonNilUUID
from app.geometry.footprint.feasibility import (
    POLICY_VERSION,
    ReviewedSetbackSnapshot,
    _diagnostic,
    _metric_footprint,
    _setback_rules,
    SetbackEvidenceError,
    assess_feasibility,
)
from app.geometry.footprint.parcel import ConfirmedMetricParcel, ParcelError, validate_confirmed_parcel
from app.geometry.footprint.setbacks import FootprintError, area_tolerance_m2, build_footprint
from app.plans.generation.contracts import GenerationInput, RegulatoryEvidence, RoomDimensions
from app.regulations import ApplicableRegulatoryConstraints, REGULATION_DIAGNOSTIC_MESSAGES, evaluate_feasibility_constraints

SCHEMA = "captain-land-validation/1"
FEASIBILITY_SCHEMA = "captain-land-feasibility/1"
EXTENDED_ROOM_TYPES = Literal[
    "bedroom", "livingRoom", "kitchen", "bathroom",
    "diningRoom", "study", "utility", "veranda",
    "garage", "storeRoom", "balcony", "staircase",
]


class LandValidationRequest(ContractModel):
    schemaVersion: Literal["captain-land-validation/1"]
    projectId: NonNilUUID
    landRevisionId: NonNilUUID
    land: MetricLand


class FeasibilityRoomSlot(ContractModel):
    slotId: NonNilUUID
    roomType: EXTENDED_ROOM_TYPES
    dimensions: RoomDimensions
    floorLevel: StrictInt = Field(default=0, ge=0, le=2)


class FeasibilityRoomProgram(ContractModel):
    level: StrictInt = Field(ge=0, le=0)
    floorCount: StrictInt = Field(default=1, ge=1, le=3)
    catalogueVersion: Literal["synthetic-fixture-v1", "residential-v2"]
    rooms: list[FeasibilityRoomSlot] = Field(min_length=1, max_length=100)


class LandFeasibilityRequest(ContractModel):
    schemaVersion: Literal["captain-land-feasibility/1"]
    projectId: NonNilUUID
    landRevisionId: NonNilUUID
    requirementsRevisionId: NonNilUUID
    land: MetricLand
    roomProgram: FeasibilityRoomProgram
    regulatoryEvidence: RegulatoryEvidence
    syntheticReviewedSetbacks: StrictBool
    applicableConstraints: ApplicableRegulatoryConstraints | None = None


class DependencyUnavailable(RuntimeError):
    """The geometry dependency (shapely) is unavailable."""


def validate_land(request: LandValidationRequest) -> dict:
    """Return a fixed-code verdict. ParcelError messages are fixed diagnostic codes by design."""
    try:
        snapshot = ConfirmedMetricParcel(
            projectId=request.projectId, landRevisionId=request.landRevisionId, land=request.land,
        )
        parcel = validate_confirmed_parcel(snapshot, request.projectId, request.landRevisionId)
    except ImportError:
        raise DependencyUnavailable() from None
    except ParcelError as error:
        return {"schemaVersion": SCHEMA, "valid": False, "code": str(error), "areaM2": None, "edgeCount": None}
    except ValueError:
        return {"schemaVersion": SCHEMA, "valid": False, "code": "POLYGON_INVALID", "areaM2": None, "edgeCount": None}
    return {
        "schemaVersion": SCHEMA,
        "valid": True,
        "code": "LAND_VALID",
        "areaM2": float(parcel.polygon.area),
        "edgeCount": len(parcel.edges),
    }


def assess_land_feasibility(request: LandFeasibilityRequest) -> dict:
    """Evaluate preliminary buildable footprint vs required ground-floor area (FR06)."""
    try:
        from shapely.errors import ShapelyError  # noqa: F401
    except ImportError:
        raise DependencyUnavailable() from None

    ground_slots = [r for r in request.roomProgram.rooms if r.floorLevel == 0] or request.roomProgram.rooms
    required_area = float(fsum(r.dimensions.minWidthM * r.dimensions.minDepthM for r in ground_slots))
    total_required_area = float(fsum(r.dimensions.minWidthM * r.dimensions.minDepthM for r in request.roomProgram.rooms))
    is_core = (
        request.roomProgram.catalogueVersion == "synthetic-fixture-v1"
        and request.roomProgram.floorCount == 1
        and request.applicableConstraints is None
        and all(r.roomType in ("bedroom", "livingRoom", "kitchen", "bathroom") and r.floorLevel == 0
                for r in request.roomProgram.rooms)
    )
    if is_core:
        gen_input = GenerationInput(
            schemaVersion="m6-generation-input/0.1-draft",
            projectId=request.projectId,
            landRevisionId=request.landRevisionId,
            requirementsRevisionId=request.requirementsRevisionId,
            land=request.land,
            roomProgram={
                "level": 0,
                "catalogueVersion": "synthetic-fixture-v1",
                "rooms": [
                    {"slotId": str(r.slotId), "roomType": r.roomType, "dimensions": r.dimensions.model_dump(mode="json")}
                    for r in request.roomProgram.rooms
                ],
            },
            adjacencyPreferences=[],
            regulatoryEvidence=request.regulatoryEvidence,
            seed=1,
        )
        confirmed = ConfirmedMetricParcel(projectId=request.projectId, landRevisionId=request.landRevisionId, land=request.land)
        snapshot = (
            ReviewedSetbackSnapshot(
                projectId=request.projectId,
                landRevisionId=request.landRevisionId,
                requirementsRevisionId=request.requirementsRevisionId,
                synthetic=True,
                regulatoryEvidence=request.regulatoryEvidence,
            )
            if request.syntheticReviewedSetbacks and request.regulatoryEvidence.status == "REVIEWED"
            else None
        )
        assumptions = AreaAssumptions(
            projectId=request.projectId,
            landRevisionId=request.landRevisionId,
            requirementsRevisionId=request.requirementsRevisionId,
            roomProgram=gen_input.roomProgram,
            additionalSpaceAreasM2=[],
            assumptionReference="captain-room-minimum-sum-v1",
        )
        return assess_feasibility(
            gen_input, confirmed_parcel=confirmed, reviewed_setbacks=snapshot, area_assumptions=assumptions,
        ).result.model_dump(mode="json")

    def finish(status: str, *codes: str, footprint=None, land_area=None, buildable_area=None, ev_status="UNVERIFIED", rule_ver=None):
        diags = []
        for c in codes:
            if c in REGULATION_DIAGNOSTIC_MESSAGES:
                diags.append({"code": c, "severity": "CRITICAL", "message": REGULATION_DIAGNOSTIC_MESSAGES[c]})
            else:
                diags.append(_diagnostic(c).model_dump(mode="json"))
        return {
            "schemaVersion": "m6-feasibility-result/0.1-draft",
            "projectId": str(request.projectId),
            "landRevisionId": str(request.landRevisionId),
            "requirementsRevisionId": str(request.requirementsRevisionId),
            "status": status,
            "buildableFootprint": footprint.model_dump(mode="json") if footprint is not None else None,
            "landAreaM2": land_area,
            "buildableAreaM2": buildable_area,
            "requiredAreaM2": required_area,
            "regulatoryEvidenceStatus": ev_status,
            "ruleSetVersion": rule_ver,
            "feasibilityPolicyVersion": POLICY_VERSION,
            "diagnostics": diags,
        }

    try:
        parcel = validate_confirmed_parcel(
            ConfirmedMetricParcel(projectId=request.projectId, landRevisionId=request.landRevisionId, land=request.land),
            request.projectId,
            request.landRevisionId,
        )
    except ParcelError as error:
        code = str(error)
        return finish("UNSUPPORTED" if code.endswith("_UNSUPPORTED") else "NEEDS_REVIEW", code)
    land_area = float(parcel.polygon.area)
    ev = request.regulatoryEvidence
    ev_status = "UNVERIFIED" if ev.status == "REVIEWED" else ev.status
    if ev.status == "MISSING":
        return finish("NEEDS_REVIEW", "SETBACK_EVIDENCE_MISSING", land_area=land_area, ev_status="MISSING")
    if ev.status == "CONFLICTING":
        return finish("NEEDS_REVIEW", "REGULATORY_EVIDENCE_CONFLICT", land_area=land_area, ev_status="CONFLICTING")
    if ev.status != "REVIEWED" or not request.syntheticReviewedSetbacks:
        return finish("NEEDS_REVIEW", "SETBACK_EVIDENCE_UNVERIFIED", land_area=land_area, ev_status=ev_status)

    try:
        distances, _ = _setback_rules(ev, len(parcel.edges))
    except SetbackEvidenceError as error:
        return finish("NEEDS_REVIEW", str(error), land_area=land_area, ev_status="CONFLICTING" if str(error) == "REGULATORY_EVIDENCE_CONFLICT" else ev_status)

    try:
        bounds = build_footprint(parcel, distances)
        buildable_area = float(bounds.candidate.area)
        footprint = None if bounds.candidate.is_empty else (parcel.land if bounds.candidate is parcel.polygon else _metric_footprint(bounds.candidate, parcel.land))
    except FootprintError as error:
        code = str(error)
        return finish("NEEDS_REVIEW" if code == "FOOTPRINT_CALCULATION_FAILED" else "UNSUPPORTED", code, land_area=land_area, ev_status="REVIEWED", rule_ver=ev.ruleSetVersion)
    except (ValidationError, ArithmeticError):
        return finish("NEEDS_REVIEW", "FOOTPRINT_CALCULATION_FAILED", land_area=land_area, ev_status="REVIEWED", rule_ver=ev.ruleSetVersion)

    compliance = evaluate_feasibility_constraints(
        land_area_m2=land_area,
        buildable_area_m2=buildable_area,
        ground_required_m2=required_area,
        total_required_m2=total_required_area,
        floor_count=request.roomProgram.floorCount,
        constraints=request.applicableConstraints,
        parking_count=sum(1 for slot in request.roomProgram.rooms if slot.roomType == "garage"),
        room_min_areas_and_widths=[
            (slot.roomType, slot.dimensions.minWidthM * slot.dimensions.minDepthM, min(slot.dimensions.minWidthM, slot.dimensions.minDepthM))
            for slot in request.roomProgram.rooms
        ],
    )
    if compliance.review_codes:
        return finish("NEEDS_REVIEW", *compliance.review_codes, footprint=footprint, land_area=land_area, buildable_area=buildable_area, ev_status="UNVERIFIED", rule_ver=ev.ruleSetVersion)
    if compliance.blocking_codes:
        return finish("INFEASIBLE", *compliance.blocking_codes, footprint=footprint, land_area=land_area, buildable_area=compliance.effective_buildable_area_m2, ev_status="REVIEWED", rule_ver=ev.ruleSetVersion)

    if buildable_area > 0 and buildable_area >= required_area:
        return finish("FEASIBLE", "PRELIMINARY_AREA_ONLY", footprint=footprint, land_area=land_area, buildable_area=buildable_area, ev_status="REVIEWED", rule_ver=ev.ruleSetVersion)
    if bounds.upper_area_m2 == 0:
        return finish("INFEASIBLE", "EMPTY_BUILDABLE_REGION", land_area=land_area, buildable_area=0.0, ev_status="REVIEWED", rule_ver=ev.ruleSetVersion)
    if required_area - bounds.upper_area_m2 > area_tolerance_m2(land_area, parcel.polygon.length):
        return finish("INFEASIBLE", "BUILDABLE_AREA_INSUFFICIENT", footprint=footprint, land_area=land_area, buildable_area=buildable_area, ev_status="REVIEWED", rule_ver=ev.ruleSetVersion)
    return finish("NEEDS_REVIEW", "FOOTPRINT_PRECISION_INCONCLUSIVE", footprint=footprint, land_area=land_area, buildable_area=buildable_area, ev_status="REVIEWED", rule_ver=ev.ruleSetVersion)
