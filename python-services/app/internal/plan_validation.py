"""Captain preliminary 2D plan-geometry validation (server-side evidence for saves and edits).

Checks the M3 draft PlanGeometry against the confirmed metric land boundary only:
* the strict M3 schema (closed rings, wall/opening references, unique entity IDs);
* one floor at level 0 (the MVP scope);
* every room is a valid, simple, positive-area polygon inside the parcel (and inside the buildable footprint when
  setback distances are supplied);
* rooms do not overlap (beyond a 1e-6 m2 numerical tolerance);
* openings fit inside their parent wall;
* optional requirement match: room counts per type equal the expected counts.

It establishes NO regulatory compliance, structural soundness, physical access or construction readiness.
"""
import json
from app.internal.openings import validate_openings
from collections import Counter
from hashlib import sha256
from typing import Annotated, Literal

from pydantic import Field

from app.geometry.footprint.contracts import ContractModel, MetricLand, NonNilUUID
from app.geometry.footprint.parcel import ConfirmedMetricParcel, ParcelError, validate_confirmed_parcel
from app.geometry.footprint.setbacks import FootprintError, build_footprint
from app.plan_editor.schemas.geometry import PlanGeometry
from app.regulations import ApplicableRegulatoryConstraints, REGULATION_DIAGNOSTIC_MESSAGES, evaluate_plan_compliance

SCHEMA = "captain-plan-validation/1"
VALIDATOR_VERSION = "captain-plan-validation/1"
OVERLAP_TOLERANCE_M2 = 1e-6
COVER_TOLERANCE_M = 1e-6

_MESSAGES = {
    **REGULATION_DIAGNOSTIC_MESSAGES,
    "PLAN_SCHEMA_INVALID": "The plan geometry violates the draft schema.",
    "LAND_INVALID": "The confirmed land boundary failed validation.",
    "COORDINATE_FRAME_MISMATCH": "Plan and land coordinate systems differ.",
    "GEOMETRY_PROCESSING_FAILED": "Geometry validation could not be completed safely.",
    "FLOOR_SCOPE_UNSUPPORTED": "Supported floor scope is 1 to 3 consecutive levels starting at level 0.",
    "ROOM_POLYGON_INVALID": "A room polygon is not a valid simple polygon with positive area.",
    "ROOM_OUTSIDE_PARCEL": "A room lies outside the confirmed land boundary.",
    "ROOM_OUTSIDE_BUILDABLE_AREA": "A room lies outside the buildable area implied by the supplied setbacks.",
    "ROOMS_OVERLAP": "Two rooms overlap.",
    "OPENING_OUTSIDE_WALL": "An opening does not fit inside its wall.",
    "OPENING_WALL_NOT_FOUND": "An opening references a wall that does not exist.",
    "OPENINGS_OVERLAP": "Two openings overlap on the same wall.",
    "WINDOW_NOT_ON_EXTERIOR": "A window does not open from a room to the outside.",
    "DOOR_CONNECTS_NO_SPACES": "A door does not connect two different spaces.",
    "DOOR_OPENS_INTO_UNUSABLE_SPACE": "A door opens into space narrower than a passage.",
    "WINDOW_FACES_INTERIOR_SPACE": "A window faces interior space instead of the outside.",
    "OPENING_CORNER_CLEARANCE": "An opening is closer to a wall corner than the design preference.",
    "PHYSICAL_ACCESS_NOT_EVALUATED": "The plan has no doors; physical access was not evaluated.",
    "NO_ENTRANCE": "No door opens to the outside.",
    "ROOM_NOT_REACHABLE": "At least one room cannot be reached through doors from an entrance.",
    "STAIRCASE_ALIGNMENT_MISSING": "Multi-floor staircases should align vertically across levels.",
    "ROOM_COUNTS_MISMATCH": "Room counts per type differ from the saved requirements.",
    "SETBACKS_INVALID": "The supplied setback distances cannot be applied to this parcel.",
    "NO_ROOMS": "The plan contains no rooms.",
}

Distance = Annotated[float, Field(ge=0, allow_inf_nan=False)]


class PlanValidationRequest(ContractModel):
    schemaVersion: Literal["captain-plan-validation/1"]
    projectId: NonNilUUID
    landRevisionId: NonNilUUID
    land: MetricLand
    setbackDistancesM: list[Distance] | None = Field(default=None, max_length=128)
    expectedRoomCounts: dict[str, Annotated[int, Field(ge=0, le=100)]] | None = None
    applicableConstraints: ApplicableRegulatoryConstraints | None = None
    geometry: dict


class DependencyUnavailable(RuntimeError):
    pass


# Non-blocking findings: they require explicit acknowledgement downstream (apply/confirm), never silent acceptance.
CIRCULATION_SPACE_TYPES = frozenset({"hallway", "foyer", "circulation"})
WARNING_CODES = frozenset({"ROOM_COUNTS_MISMATCH", "OPENING_CORNER_CLEARANCE", "PHYSICAL_ACCESS_NOT_EVALUATED", "NO_ENTRANCE",
                           "DOOR_OPENS_INTO_UNUSABLE_SPACE", "WINDOW_FACES_INTERIOR_SPACE",
                           "ROOM_NOT_REACHABLE", "STAIRCASE_ALIGNMENT_MISSING"})


def canonical_hash(value: object) -> str:
    return sha256(json.dumps(value, sort_keys=True, separators=(",", ":")).encode()).hexdigest()


def _result(valid: bool, requirements_match: bool | None, codes: list[str], geometry_hash: str | None) -> dict:
    unique = list(dict.fromkeys(codes))
    return {
        "schemaVersion": SCHEMA,
        "validatorVersion": VALIDATOR_VERSION,
        "geometryValid": valid,
        "requirementsMatch": requirements_match,
        "geometryHash": geometry_hash,
        # A room-count mismatch is reported via requirementsMatch=false and needs explicit acknowledgement downstream;
        # it is a WARNING. Every geometry failure is CRITICAL (blocking).
        "diagnostics": [{"code": c, "severity": "WARNING" if c in WARNING_CODES else "CRITICAL",
                         "message": _MESSAGES[c]} for c in unique],
    }


def validate_plan(request: PlanValidationRequest) -> dict:
    try:
        from shapely.errors import ShapelyError
    except ImportError:
        raise DependencyUnavailable() from None

    try:
        return _validate_plan(request)
    except (ShapelyError, ArithmeticError, ValueError, TypeError):
        return _result(False, None, ["GEOMETRY_PROCESSING_FAILED"], None)


def _validate_plan(request: PlanValidationRequest) -> dict:
    try:
        from shapely.geometry import Polygon
    except ImportError:
        raise DependencyUnavailable() from None

    try:
        # Strict JSON-mode validation (no type coercion), as for generated alternatives.
        geometry = PlanGeometry.model_validate_json(json.dumps(request.geometry), strict=True)
    except ValueError:
        return _result(False, None, ["PLAN_SCHEMA_INVALID"], None)
    geometry_hash = canonical_hash(request.geometry)
    if str(geometry.projectId) != str(request.projectId) or str(geometry.landRevisionId) != str(request.landRevisionId):
        return _result(False, None, ["PLAN_SCHEMA_INVALID"], geometry_hash)

    try:
        parcel = validate_confirmed_parcel(
            ConfirmedMetricParcel(projectId=request.projectId, landRevisionId=request.landRevisionId, land=request.land),
            request.projectId, request.landRevisionId)
    except (ParcelError, ValueError):
        return _result(False, None, ["LAND_INVALID"], geometry_hash)

    if geometry.coordinateSystem.model_dump(mode="json") != request.land.coordinateSystem.model_dump(mode="json"):
        return _result(False, None, ["COORDINATE_FRAME_MISMATCH"], geometry_hash)

    codes: list[str] = []
    buildable = None
    if request.setbackDistancesM is not None:
        try:
            if len(request.setbackDistancesM) != len(parcel.edges):
                raise FootprintError("SETBACK_INVALID")
            buildable = build_footprint(parcel, tuple(request.setbackDistancesM)).candidate
        except FootprintError:
            codes.append("SETBACKS_INVALID")

    if not (1 <= len(geometry.floors) <= 3) or [f.level for f in geometry.floors] != list(range(len(geometry.floors))):
        return _result(False, None, ["FLOOR_SCOPE_UNSUPPORTED"], geometry_hash)

    all_rooms = [room for floor in geometry.floors for room in floor.rooms]
    if not all_rooms:
        codes.append("NO_ROOMS")

    ground_stairs = []
    for idx, floor in enumerate(geometry.floors):
        shapes = []
        floor_stairs = []
        for room in floor.rooms:
            polygon = Polygon([(p.x, p.y) for p in room.polygon])
            if not polygon.is_valid or polygon.area <= 0:
                codes.append("ROOM_POLYGON_INVALID")
                continue
            if not parcel.polygon.buffer(COVER_TOLERANCE_M).covers(polygon):
                codes.append("ROOM_OUTSIDE_PARCEL")
            elif buildable is not None and not buildable.buffer(COVER_TOLERANCE_M).covers(polygon):
                codes.append("ROOM_OUTSIDE_BUILDABLE_AREA")
            shapes.append(polygon)
            if room.type == "staircase":
                floor_stairs.append(polygon)
        for index, first in enumerate(shapes):
            for second in shapes[index + 1:]:
                if first.intersection(second).area > OVERLAP_TOLERANCE_M2:
                    codes.append("ROOMS_OVERLAP")
        codes.extend(code for code, _ in validate_openings(request.geometry["floors"][idx], upper_floor=(floor.level > 0)))
        if floor.level == 0:
            ground_stairs = floor_stairs
        elif len(geometry.floors) > 1:
            if not ground_stairs or not floor_stairs or not any(
                gs.intersection(fs).area > OVERLAP_TOLERANCE_M2 for gs in ground_stairs for fs in floor_stairs
            ):
                codes.append("STAIRCASE_ALIGNMENT_MISSING")

    requirements_match = None
    if request.expectedRoomCounts is not None:
        # Generated circulation spaces (hallways) are not customer-requested rooms.
        actual = Counter(room.type for room in all_rooms if room.type not in CIRCULATION_SPACE_TYPES)
        expected = Counter({k: v for k, v in request.expectedRoomCounts.items() if v > 0})
        if len(geometry.floors) > 1 and "staircase" not in expected:
            actual.pop("staircase", None)
        requirements_match = actual == expected
        if not requirements_match:
            codes.append("ROOM_COUNTS_MISMATCH")

    if request.applicableConstraints is not None:
        compliance = evaluate_plan_compliance(
            land_area_m2=float(parcel.polygon.area),
            floors=[f.model_dump(mode="json") for f in geometry.floors],
            constraints=request.applicableConstraints,
        )
        codes.extend(compliance.review_codes)
        codes.extend(compliance.blocking_codes)

    return _result(not any(c not in WARNING_CODES for c in codes), requirements_match, codes, geometry_hash)
