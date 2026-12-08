"""Authoritative room-slot mapping (WP09 / BL-19).

Every room a customer asks for is a *slot* with a stable id. The engine writes that id onto the space it builds
for the slot (``Space.slotId``), editing carries it with the use of the room, and this module checks the mapping
of one geometry document against the programme deterministically: nothing is inferred from a display label.

The checks are measurements and comparisons only. A failure here says the plan does not realise the programme —
never that a plan is, or is not, legally compliant.
"""
from __future__ import annotations

ISSUE_SEVERITY = {
    "SLOT_NOT_PLACED": "BLOCKING",
    "SLOT_PLACED_TWICE": "BLOCKING",
    "SLOT_WRONG_ROOM_TYPE": "BLOCKING",
    "SLOT_ON_WRONG_FLOOR": "WARNING",
    "SLOT_BELOW_MINIMUM_SIZE": "BLOCKING",
    "SLOT_BELOW_PREFERRED_SIZE": "WARNING",
    "ATTACHED_BATHROOM_NOT_ADJACENT": "WARNING",
    "ADJACENCY_NOT_ACHIEVED": "WARNING",
    "SPACE_REFERENCES_UNKNOWN_SLOT": "BLOCKING",
}


def _issue(code: str, message: str, refs=()) -> dict:
    return {"code": code, "severity": ISSUE_SEVERITY[code], "message": message, "refs": sorted(map(str, refs))}


def _extent(polygon) -> tuple[float, float]:
    xs = [p["x"] for p in polygon]
    ys = [p["y"] for p in polygon]
    return round(max(xs) - min(xs), 3), round(max(ys) - min(ys), 3)


def _fits(width: float, depth: float, need_w: float, need_d: float) -> bool:
    """A room satisfies a required size in either orientation."""
    tol = 1e-3
    return (width + tol >= need_w and depth + tol >= need_d) or (width + tol >= need_d and depth + tol >= need_w)


def _touching(a, b) -> bool:
    from shapely.geometry import Polygon

    pa = Polygon([(p["x"], p["y"]) for p in a["polygon"]])
    pb = Polygon([(p["x"], p["y"]) for p in b["polygon"]])
    return pa.distance(pb) < 0.45  # one interior wall thickness and its tolerance


def validate_slots(geometry: dict, slots, requirements=None) -> dict:
    """Check one bm-geometry document against the room programme it was generated from.

    ``slots`` are the requested room slots (slotId, roomType, floorLevel, dimensions); ``requirements`` is the
    optional bm-requirements/3.0 document whose attached-bathroom and adjacency pairs are checked as well.
    Returns ``{"schemaVersion", "passed", "placed", "requested", "issues", "slots": [...]}``.
    """
    spaces: dict[str, list[dict]] = {}
    unknown: list[str] = []
    by_slot = {str(s.slotId): s for s in slots}
    for floor in geometry["floors"]:
        for space in floor["spaces"]:
            slot_id = space.get("slotId")
            if not slot_id:
                continue
            if slot_id not in by_slot:
                unknown.append(space["id"])
                continue
            spaces.setdefault(slot_id, []).append({**space, "level": floor["level"]})

    issues: list[dict] = []
    rows: list[dict] = []
    for space_id in sorted(unknown):
        issues.append(_issue("SPACE_REFERENCES_UNKNOWN_SLOT",
                             "A space claims a requirement slot that is not in the programme.", [space_id]))
    wanted = {str(r.slotId): r for r in (requirements.rooms if requirements else [])}
    for slot_id, slot in sorted(by_slot.items()):
        placed = spaces.get(slot_id, [])
        row = {"slotId": slot_id, "roomType": slot.roomType, "requestedLevel": getattr(slot, "floorLevel", 0) or 0,
               "spaceIds": sorted(s["id"] for s in placed), "status": "MET"}
        if not placed:
            row["status"] = "NOT_MET"
            issues.append(_issue("SLOT_NOT_PLACED", f"No space realises the requested {slot.roomType}.", [slot_id]))
            rows.append(row)
            continue
        if len(placed) > 1:
            row["status"] = "NOT_MET"
            issues.append(_issue("SLOT_PLACED_TWICE", f"{len(placed)} spaces claim the same requirement slot.",
                                 [slot_id, *(s["id"] for s in placed)]))
        space = placed[0]
        row["level"] = space["level"]
        if space["type"] != slot.roomType:
            row["status"] = "NOT_MET"
            issues.append(_issue("SLOT_WRONG_ROOM_TYPE",
                                 f"The slot asks for a {slot.roomType} but the space is a {space['type']}.", [slot_id]))
        if space["level"] != row["requestedLevel"]:
            row["status"] = "PARTIAL" if row["status"] == "MET" else row["status"]
            issues.append(_issue("SLOT_ON_WRONG_FLOOR",
                                 f"The {slot.roomType} is on level {space['level']}, not level {row['requestedLevel']}.",
                                 [slot_id]))
        width, depth = _extent(space["polygon"])
        row["widthM"], row["depthM"] = width, depth
        dims = getattr(slot, "dimensions", None)
        need_w = getattr(dims, "minWidthM", None) if dims else None
        need_d = getattr(dims, "minDepthM", None) if dims else None
        if need_w and need_d and not _fits(width, depth, need_w, need_d):
            row["status"] = "NOT_MET"
            issues.append(_issue("SLOT_BELOW_MINIMUM_SIZE",
                                 f"{width:.2f} x {depth:.2f} m is smaller than the requested minimum "
                                 f"{need_w:.2f} x {need_d:.2f} m.", [slot_id]))
        want = wanted.get(slot_id)
        if want is not None and want.preferredWidthM and want.preferredDepthM \
                and not _fits(width, depth, want.preferredWidthM, want.preferredDepthM):
            if row["status"] == "MET":
                row["status"] = "PARTIAL"
            issues.append(_issue("SLOT_BELOW_PREFERRED_SIZE",
                                 f"{width:.2f} x {depth:.2f} m is below the preferred "
                                 f"{want.preferredWidthM:.2f} x {want.preferredDepthM:.2f} m.", [slot_id]))
        rows.append(row)

    if requirements is not None:
        for pair in requirements.attachedBathrooms:
            bed = spaces.get(str(pair.bedroomSlotId), [])
            bath = spaces.get(str(pair.bathroomSlotId), [])
            if bed and bath and not _touching(bed[0], bath[0]):
                issues.append(_issue("ATTACHED_BATHROOM_NOT_ADJACENT",
                                     "The attached bathroom does not share a wall with its bedroom.",
                                     [pair.bedroomSlotId, pair.bathroomSlotId]))
        for link in requirements.adjacency:
            a = spaces.get(str(link.fromSlotId), [])
            b = spaces.get(str(link.toSlotId), [])
            if not (a and b):
                continue
            near = _touching(a[0], b[0])
            if (link.relationship == "ADJACENT") != near:
                issues.append(_issue("ADJACENCY_NOT_ACHIEVED",
                                     f"The two rooms are {'not ' if link.relationship == 'ADJACENT' else ''}adjacent, "
                                     f"but {link.relationship.lower()} was requested.", [link.fromSlotId, link.toSlotId]))

    blocking = [i for i in issues if i["severity"] == "BLOCKING"]
    return {
        "schemaVersion": "bm-slot-mapping/1",
        "passed": not blocking,
        "requested": len(by_slot),
        "placed": sum(1 for r in rows if r["status"] != "NOT_MET"),
        "issues": issues,
        "slots": rows,
    }
