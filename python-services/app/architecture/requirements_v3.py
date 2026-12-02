"""Advanced customer requirements (``bm-requirements/3.0``, Work Package 01).

The requirements document complements the room programme (slots) of a generation request. It is *used*:

* conflicts are detected before generation (``detect_conflicts``); a BLOCKING conflict stops generation with
  ``REQUIREMENTS_CONFLICT`` and every conflict listed, nothing is silently dropped;
* it steers the engine (``engine_preferences``): attached bathrooms become en-suite layouts, the architectural
  style selects preferred footprints, the target area and budget choose the sizing, accessibility raises door
  widths;
* every concept is evaluated against it (``evaluate``); a MANDATORY requirement that is not met rejects the
  concept, a PREFERRED one lowers its requirements-satisfaction score and is reported.

Every threshold here is a concept-design default, not a regulation.
"""
from __future__ import annotations

from typing import Annotated, Literal

from pydantic import Field, model_validator

from app.geometry.footprint.contracts import ContractModel

Priority = Literal["MANDATORY", "PREFERRED"]
SlotRef = Annotated[str, Field(min_length=1, max_length=64)]
Metres = Annotated[float, Field(gt=0, le=60, allow_inf_nan=False)]

ROLE_TYPES = {
    "MASTER_BEDROOM": "bedroom", "GUEST_ROOM": "bedroom", "CHILD_BEDROOM": "bedroom", "HOME_OFFICE": "study",
    "LAUNDRY": "utility", "STORAGE": "storeRoom", "TERRACE": "balcony", "FAMILY_LIVING": "livingRoom",
}
ROLE_LABELS = {"MASTER_BEDROOM": "Master bedroom", "GUEST_ROOM": "Guest room", "CHILD_BEDROOM": "Bedroom",
               "HOME_OFFICE": "Home office", "LAUNDRY": "Laundry", "STORAGE": "Storage", "TERRACE": "Terrace",
               "FAMILY_LIVING": "Family living"}
STYLE_FOOTPRINTS = {
    "ANY": (), "COMPACT_MODERN": ("RECTANGULAR", "STEPPED"), "LINEAR": ("LINEAR",), "L_SHAPED": ("L_SHAPED",),
    "COURTYARD": ("COURTYARD",), "U_SHAPED": ("U_SHAPED",),
}
SINGLE_STOREY_STYLES = frozenset({"L_SHAPED", "COURTYARD", "U_SHAPED"})
TARGET_AREA_MET = 0.10
TARGET_AREA_PARTIAL = 0.25
PROGRAMME_OVERHEAD = 1.15  # walls + minimum circulation over the sum of minimum room areas (concept default)


class RoomRequirementV3(ContractModel):
    slotId: SlotRef
    role: Literal[tuple(ROLE_TYPES)] | None = None  # type: ignore[valid-type]
    preferredWidthM: Metres | None = None
    preferredDepthM: Metres | None = None
    priority: Priority = "PREFERRED"


class AttachedBathroomV3(ContractModel):
    bedroomSlotId: SlotRef
    bathroomSlotId: SlotRef
    priority: Priority = "MANDATORY"


class AdjacencyV3(ContractModel):
    fromSlotId: SlotRef
    toSlotId: SlotRef
    relationship: Literal["ADJACENT", "SEPARATED"]
    priority: Priority = "PREFERRED"


class AccessibilityV3(ContractModel):
    groundFloorBedroom: bool = False
    stepFreeEntrance: bool = False
    minDoorWidthM: Annotated[float, Field(ge=0.7, le=1.5)] | None = None
    priority: Priority = "PREFERRED"


class RequirementsV3(ContractModel):
    schemaVersion: Literal["bm-requirements/3.0"]
    storeys: int = Field(ge=1, le=3)
    rooms: list[RoomRequirementV3] = Field(default_factory=list, max_length=100)
    attachedBathrooms: list[AttachedBathroomV3] = Field(default_factory=list, max_length=20)
    adjacency: list[AdjacencyV3] = Field(default_factory=list, max_length=200)
    targetBuildingAreaM2: Annotated[float, Field(gt=10, le=5000)] | None = None
    targetAreaPriority: Priority = "PREFERRED"
    privacy: Literal["STANDARD", "HIGH"] = "STANDARD"
    naturalLight: Literal["STANDARD", "HIGH"] = "STANDARD"
    accessibility: AccessibilityV3 = AccessibilityV3()
    style: Literal[tuple(STYLE_FOOTPRINTS)] = "ANY"  # type: ignore[valid-type]
    stylePriority: Priority = "PREFERRED"
    budget: Literal["ECONOMY", "STANDARD", "PREMIUM"] = "STANDARD"
    parkingSpaces: int | None = Field(default=None, ge=0, le=10)
    parkingPriority: Priority = "PREFERRED"
    # Slot-independent form used by clients that do not know slot ids: the engine pairs this many bedrooms with
    # bathrooms on the same floor (deterministic slot order) and adds them to attachedBathrooms.
    ensuiteBedrooms: int = Field(default=0, ge=0, le=10)
    ensuitePriority: Priority = "PREFERRED"

    @model_validator(mode="after")
    def _unique_rooms(self) -> "RequirementsV3":
        ids = [r.slotId for r in self.rooms]
        if len(ids) != len(set(ids)):
            raise ValueError("each slot may have one room requirement")
        return self


def _conflict(code: str, severity: str, message: str, refs=()) -> dict:
    return {"code": code, "severity": severity, "message": message, "refs": sorted(map(str, refs))}


def detect_conflicts(req: RequirementsV3, slots, floor_count: int, max_gfa_m2: float | None = None,
                     plinth_m: float | None = None) -> list[dict]:
    """Deterministic pre-generation checks. BLOCKING conflicts stop generation; WARNINGs are reported."""
    by_id = {str(s.slotId): s for s in slots}
    out: list[dict] = []

    def need(ref: str) -> object | None:
        if ref not in by_id:
            out.append(_conflict("UNKNOWN_SLOT_REFERENCE", "BLOCKING", f"Requirement refers to an unknown room {ref}.", [ref]))
            return None
        return by_id[ref]

    if req.storeys != floor_count:
        out.append(_conflict("STOREYS_MISMATCH", "BLOCKING",
                             f"Requirements ask for {req.storeys} storey(s) but the programme has {floor_count}."))
    for r in req.rooms:
        slot = need(r.slotId)
        if slot is None:
            continue
        if r.role and ROLE_TYPES[r.role] != slot.roomType:
            out.append(_conflict("ROLE_TYPE_MISMATCH", "BLOCKING",
                                 f"Role {r.role} needs a {ROLE_TYPES[r.role]}, not a {slot.roomType}.", [r.slotId]))
        dims = slot.dimensions
        for pref, lo, hi, label in ((r.preferredWidthM, dims.minWidthM, getattr(dims, "maxWidthM", None), "width"),
                                    (r.preferredDepthM, dims.minDepthM, getattr(dims, "maxDepthM", None), "depth")):
            if pref is None:
                continue
            if pref < lo - 1e-9:
                out.append(_conflict("PREFERRED_BELOW_MINIMUM", "WARNING",
                                     f"Preferred {label} {pref} m is below the minimum {lo} m; the minimum is kept.", [r.slotId]))
            if hi is not None and pref > hi + 1e-9:
                out.append(_conflict("PREFERRED_ABOVE_MAXIMUM", "BLOCKING",
                                     f"Preferred {label} {pref} m exceeds the maximum {hi} m.", [r.slotId]))
    if sum(1 for r in req.rooms if r.role == "MASTER_BEDROOM") > 1:
        out.append(_conflict("MULTIPLE_MASTER_BEDROOMS", "WARNING", "More than one room is marked as the master bedroom."))
    seen_baths: set[str] = set()
    for a in req.attachedBathrooms:
        bed, bath = need(a.bedroomSlotId), need(a.bathroomSlotId)
        if bed is None or bath is None:
            continue
        if bed.roomType != "bedroom" or bath.roomType != "bathroom":
            out.append(_conflict("ATTACHED_BATHROOM_TYPE_INVALID", "BLOCKING",
                                 "An attached bathroom must link a bedroom and a bathroom.", [a.bedroomSlotId, a.bathroomSlotId]))
        if a.bathroomSlotId in seen_baths:
            out.append(_conflict("BATHROOM_ATTACHED_TWICE", "BLOCKING", "One bathroom is attached to two bedrooms.",
                                 [a.bathroomSlotId]))
        seen_baths.add(a.bathroomSlotId)
        if getattr(bed, "floorLevel", 0) != getattr(bath, "floorLevel", 0):
            out.append(_conflict("ATTACHED_BATHROOM_DIFFERENT_FLOOR", "BLOCKING",
                                 "An attached bathroom must be on the same floor as its bedroom.", [a.bedroomSlotId, a.bathroomSlotId]))
    pairs: dict[frozenset, set[str]] = {}
    for a in req.adjacency:
        if need(a.fromSlotId) is None or need(a.toSlotId) is None:
            continue
        if a.fromSlotId == a.toSlotId:
            out.append(_conflict("ADJACENCY_SELF_REFERENCE", "BLOCKING", "A room cannot be adjacent to itself.", [a.fromSlotId]))
            continue
        pairs.setdefault(frozenset((a.fromSlotId, a.toSlotId)), set()).add(a.relationship)
        kinds = {by_id[a.fromSlotId].roomType, by_id[a.toSlotId].roomType}
        if req.privacy == "HIGH" and a.relationship == "ADJACENT" and "bedroom" in kinds and kinds & {"livingRoom", "diningRoom", "kitchen"}:
            out.append(_conflict("PRIVACY_ADJACENCY_TENSION", "WARNING",
                                 "High privacy is requested but a bedroom is asked to adjoin a day room.", [a.fromSlotId, a.toSlotId]))
    for pair, rels in pairs.items():
        if len(rels) > 1:
            out.append(_conflict("ADJACENCY_CONTRADICTION", "BLOCKING",
                                 "The same two rooms are asked to be both adjacent and separated.", pair))
    min_area = sum(s.dimensions.minWidthM * s.dimensions.minDepthM for s in slots) * PROGRAMME_OVERHEAD
    if req.targetBuildingAreaM2 is not None:
        severity = "BLOCKING" if req.targetAreaPriority == "MANDATORY" else "WARNING"
        if req.targetBuildingAreaM2 < min_area:
            out.append(_conflict("TARGET_AREA_BELOW_PROGRAMME", severity,
                                 f"Target area {req.targetBuildingAreaM2:.0f} m² is below the {min_area:.0f} m² the "
                                 "minimum room sizes need with walls and circulation."))
        if max_gfa_m2 is not None and req.targetBuildingAreaM2 > max_gfa_m2 + 1e-6:
            out.append(_conflict("TARGET_AREA_ABOVE_CAPACITY", severity,
                                 f"Target area {req.targetBuildingAreaM2:.0f} m² exceeds the {max_gfa_m2:.0f} m² the "
                                 "buildable envelope allows."))
        if req.budget == "ECONOMY" and req.targetBuildingAreaM2 > 1.5 * min_area:
            out.append(_conflict("ECONOMY_BUDGET_LARGE_TARGET", "WARNING",
                                 "An economy budget is selected with a target area well above the programme minimum."))
    access = req.accessibility
    if access.groundFloorBedroom:
        ground = {s.roomType for s in slots if getattr(s, "floorLevel", 0) == 0}
        if not {"bedroom", "bathroom"} <= ground:
            out.append(_conflict("GROUND_FLOOR_BEDROOM_NOT_IN_PROGRAMME",
                                 "BLOCKING" if access.priority == "MANDATORY" else "WARNING",
                                 "An accessible ground-floor bedroom needs a bedroom and a bathroom on the ground floor."))
    if access.stepFreeEntrance and (plinth_m is None or plinth_m > 0):
        out.append(_conflict("STEP_FREE_ENTRANCE_NEEDS_RAMP_DESIGN", "WARNING",
                             "A step-free entrance needs a ramp or level-access design that this concept does not "
                             "produce; it is marked for professional review."))
    if req.style in SINGLE_STOREY_STYLES and floor_count > 1:
        out.append(_conflict("STYLE_SINGLE_STOREY_ONLY", "BLOCKING" if req.stylePriority == "MANDATORY" else "WARNING",
                             f"The {req.style.replace('_', '-').lower()} layout is generated for single-storey homes only."))
    if req.parkingSpaces == 0 and any(s.roomType == "garage" for s in slots):
        out.append(_conflict("GARAGE_WITHOUT_PARKING", "WARNING", "A garage is requested with zero parking spaces."))
    return out


def resolve_slot_free(req: RequirementsV3 | None, slots) -> tuple[RequirementsV3 | None, list[dict]]:
    """Expand ``ensuiteBedrooms`` into explicit attachedBathrooms against the actual slots (and report shortfalls)."""
    if req is None or req.ensuiteBedrooms == 0:
        return req, []
    taken_baths = {a.bathroomSlotId for a in req.attachedBathrooms}
    taken_beds = {a.bedroomSlotId for a in req.attachedBathrooms}
    ordered = sorted(slots, key=lambda s: (getattr(s, "floorLevel", 0), s.roomType, str(s.slotId)))
    pairs: list[AttachedBathroomV3] = []
    for bed in (s for s in ordered if s.roomType == "bedroom" and str(s.slotId) not in taken_beds):
        if len(pairs) >= req.ensuiteBedrooms:
            break
        bath = next((s for s in ordered if s.roomType == "bathroom" and str(s.slotId) not in taken_baths
                     and getattr(s, "floorLevel", 0) == getattr(bed, "floorLevel", 0)), None)
        if bath is None:
            continue
        taken_baths.add(str(bath.slotId))
        pairs.append(AttachedBathroomV3(bedroomSlotId=str(bed.slotId), bathroomSlotId=str(bath.slotId), priority=req.ensuitePriority))
    conflicts = []
    if len(pairs) < req.ensuiteBedrooms:
        conflicts.append(_conflict("ENSUITE_BATHROOMS_INSUFFICIENT", "BLOCKING" if req.ensuitePriority == "MANDATORY" else "WARNING",
                                   f"{req.ensuiteBedrooms} en-suite bedroom(s) requested but only {len(pairs)} bedroom/bathroom "
                                   "pair(s) exist on the same floor."))
    return req.model_copy(update={"attachedBathrooms": [*req.attachedBathrooms, *pairs]}), conflicts


def engine_preferences(req: RequirementsV3 | None, strategies: tuple[str, ...]):
    from app.architecture.engine import EnginePreferences

    if req is None:
        return EnginePreferences(strategies=strategies)
    preferred = STYLE_FOOTPRINTS[req.style]
    if not preferred and req.naturalLight == "HIGH":
        preferred = ("COURTYARD", "U_SHAPED", "L_SHAPED")
    return EnginePreferences(
        strategies=strategies,
        ensuites=tuple(sorted((a.bathroomSlotId, a.bedroomSlotId) for a in req.attachedBathrooms)),
        preferredFootprints=preferred,
        targetGrossM2=req.targetBuildingAreaM2,
        economy=req.budget == "ECONOMY",
    )


# ------------------------------------------------------------------------------------------------ evaluation
def _polys(floor: dict):
    from shapely.geometry import Polygon

    return {r["id"]: Polygon([(p["x"], p["y"]) for p in r["polygon"]]) for r in floor["rooms"]}


def _slot_room(floors: list[dict], slot_id: str):
    for f in floors:
        for r in f["rooms"]:
            if r["id"].endswith(slot_id) or r.get("slotId") == slot_id:
                return f, r
    return None, None


def evaluate(req: RequirementsV3 | None, floors: list[dict], *, footprint: str, gross_m2: float,
             slot_of_room: dict[str, str], parking_bays: int | None = None) -> list[dict]:
    """Per-requirement outcome for one concept: MET | PARTIAL | NOT_MET | REVIEW_REQUIRED."""
    if req is None:
        return []
    room_of = {slot: rid for rid, slot in slot_of_room.items()}
    rooms = {r["id"]: (f, r) for f in floors for r in f["rooms"]}
    out: list[dict] = []

    def add(requirement: str, priority: str, status: str, detail: str, refs=()) -> None:
        out.append({"requirement": requirement, "priority": priority, "status": status, "detail": detail,
                    "refs": sorted(map(str, refs))})

    door_walls: dict[int, dict[str, list[str]]] = {}
    for f in floors:
        owners: dict[str, list[str]] = {}
        for r in f["rooms"]:
            for w in r["wallIds"]:
                owners.setdefault(w, []).append(r["id"])
        door_walls[f["level"]] = owners
    doors = [(f["level"], o) for f in floors for o in f["openings"] if o["type"] == "door"]

    def doors_of(rid: str):
        level = rooms[rid][0]["level"]
        return [door_walls[level].get(o["wallId"], []) for lvl, o in doors if lvl == level and rid in door_walls[level].get(o["wallId"], [])]

    for a in req.attachedBathrooms:
        bath, bed = room_of.get(a.bathroomSlotId), room_of.get(a.bedroomSlotId)
        ok = bath is not None and bed is not None and doors_of(bath) and all(set(d) == {bath, bed} for d in doors_of(bath))
        add("ATTACHED_BATHROOM", a.priority, "MET" if ok else "NOT_MET",
            "Bathroom opens only from its bedroom." if ok else "The bathroom is not reached through its bedroom only.",
            [a.bedroomSlotId, a.bathroomSlotId])
    for adj in req.adjacency:
        ra, rb = room_of.get(adj.fromSlotId), room_of.get(adj.toSlotId)
        if ra is None or rb is None:
            add("ADJACENCY", adj.priority, "NOT_MET", "Room not placed.", [adj.fromSlotId, adj.toSlotId])
            continue
        (fa, pa), (fb, pb) = rooms[ra], rooms[rb]
        shared = 0.0
        if fa["level"] == fb["level"]:
            polys = _polys(fa)
            shared = polys[ra].boundary.intersection(polys[rb].boundary).length
        met = shared >= 0.6 if adj.relationship == "ADJACENT" else shared < 1e-6
        add(f"ADJACENCY_{adj.relationship}", adj.priority, "MET" if met else "NOT_MET",
            f"Shared wall {shared:.2f} m.", [adj.fromSlotId, adj.toSlotId])
    for rr in req.rooms:
        rid = room_of.get(rr.slotId)
        if rid is None or (rr.preferredWidthM is None and rr.preferredDepthM is None):
            continue
        x0, y0, x1, y1 = _polys(rooms[rid][0])[rid].bounds
        have = sorted((x1 - x0, y1 - y0))
        want = sorted(v for v in (rr.preferredWidthM, rr.preferredDepthM) if v is not None)
        ok = all(h + 0.05 >= w for h, w in zip(reversed(have), reversed(want)))
        add("PREFERRED_ROOM_SIZE", rr.priority, "MET" if ok else "PARTIAL",
            f"Room {have[1]:.2f} × {have[0]:.2f} m (centreline) for preferred {' × '.join(f'{v:.2f}' for v in reversed(want))} m.",
            [rr.slotId])
    if req.targetBuildingAreaM2 is not None:
        dev = abs(gross_m2 - req.targetBuildingAreaM2) / req.targetBuildingAreaM2
        status = "MET" if dev <= TARGET_AREA_MET else "PARTIAL" if dev <= TARGET_AREA_PARTIAL else "NOT_MET"
        add("TARGET_BUILDING_AREA", req.targetAreaPriority, status,
            f"Gross floor area {gross_m2:.1f} m² for a target of {req.targetBuildingAreaM2:.0f} m² ({dev:.0%} deviation).")
    if req.style != "ANY":
        ok = footprint in STYLE_FOOTPRINTS[req.style]
        add("ARCHITECTURAL_STYLE", req.stylePriority, "MET" if ok else "NOT_MET",
            f"Footprint is {footprint.replace('_', '-').lower()}.")
    if req.privacy == "HIGH":
        bad = 0
        for f in floors:
            polys = _polys(f)
            beds = [r for r in f["rooms"] if r["type"] == "bedroom"]
            day = [r for r in f["rooms"] if r["type"] in ("livingRoom", "diningRoom", "kitchen", "veranda")]
            bad += sum(1 for b in beds if any(polys[b["id"]].boundary.intersection(polys[d["id"]].boundary).length >= 0.6 for d in day))
        add("PRIVACY_HIGH", "PREFERRED", "MET" if bad == 0 else "PARTIAL",
            "No bedroom shares a wall with a day room." if bad == 0 else f"{bad} bedroom(s) share a wall with a day room.")
    if req.naturalLight == "HIGH":
        lit = total = 0
        for f in floors:
            windows = {o["wallId"] for o in f["openings"] if o["type"] == "window"}
            for r in f["rooms"]:
                if r["type"] in ("livingRoom", "diningRoom", "kitchen", "bedroom", "study"):
                    total += 1
                    lit += 1 if sum(1 for w in r["wallIds"] if w in windows) >= 1 else 0
        add("NATURAL_LIGHT_HIGH", "PREFERRED", "MET" if lit == total and footprint != "RECTANGULAR" else "PARTIAL",
            f"{lit} of {total} habitable rooms have a window; footprint {footprint.replace('_', '-').lower()}.")
    access = req.accessibility
    if access.groundFloorBedroom:
        ground = next((f for f in floors if f["level"] == 0), None)
        types = {r["type"] for r in ground["rooms"]} if ground else set()
        ok = {"bedroom", "bathroom"} <= types
        add("ACCESSIBLE_GROUND_FLOOR_BEDROOM", access.priority, "MET" if ok else "NOT_MET",
            "Bedroom and bathroom on the ground floor." if ok else "No bedroom with a bathroom on the ground floor.")
    if access.minDoorWidthM:
        narrow = [o for _, o in doors if o["width"] + 1e-9 < access.minDoorWidthM]
        add("MIN_DOOR_WIDTH", access.priority, "MET" if not narrow else "NOT_MET",
            f"{len(narrow)} door(s) narrower than {access.minDoorWidthM} m.")
    if access.stepFreeEntrance:
        add("STEP_FREE_ENTRANCE", access.priority, "REVIEW_REQUIRED",
            "Level access or a ramp must be designed by a professional; not produced by the concept engine.")
    if req.parkingSpaces is not None:
        bays = parking_bays or 0
        add("PARKING_SPACES", req.parkingPriority, "MET" if bays >= req.parkingSpaces else "NOT_MET",
            f"{bays} of {req.parkingSpaces} parking bay(s) placed with road access.")
    return out


def satisfaction_score(results: list[dict]) -> float:
    weights = {"MANDATORY": 2.0, "PREFERRED": 1.0}
    value = {"MET": 1.0, "PARTIAL": 0.5, "NOT_MET": 0.0, "REVIEW_REQUIRED": 0.5}
    total = sum(weights[r["priority"]] for r in results)
    return sum(weights[r["priority"]] * value[r["status"]] for r in results) / total if total else 1.0


def unmet_mandatory(results: list[dict]) -> list[str]:
    return [r["requirement"] for r in results if r["priority"] == "MANDATORY" and r["status"] == "NOT_MET"]


class RequirementsCheckRequestV3(ContractModel):
    """Pre-generation conflict check for the requirements step (no generation, no persistence)."""

    schemaVersion: Literal["captain-requirements-check/3"]
    requirements: RequirementsV3
    rooms: list[dict] = Field(min_length=1, max_length=100)  # ExtendedRoomSlot payloads
    floorCount: int = Field(ge=1, le=3)
    maxGrossFloorAreaM2: Annotated[float, Field(gt=0, le=100000)] | None = None
    plinthM: Annotated[float, Field(ge=0, le=3)] | None = None


def check_requirements_request(req: RequirementsCheckRequestV3) -> dict:
    from app.internal.generation import ExtendedRoomSlot

    slots = [ExtendedRoomSlot.model_validate(r) for r in req.rooms]
    resolved, extra = resolve_slot_free(req.requirements, slots)
    conflicts = extra + detect_conflicts(resolved, slots, req.floorCount, req.maxGrossFloorAreaM2, req.plinthM)
    return {"schemaVersion": "captain-requirements-check-result/3", "valid": not any(c["severity"] == "BLOCKING" for c in conflicts),
            "conflicts": conflicts}
