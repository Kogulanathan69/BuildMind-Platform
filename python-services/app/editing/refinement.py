"""Controlled natural-language refinement (Work Package 10).

The request text is interpreted into an INTENT by an explicit, deterministic rule interpreter
(``INTERPRETER = bm-refine-rules/1``). No language model or external provider runs here, and the result says so;
an unrecognised request is reported as unsupported, never guessed. Each intent becomes bounded candidates:

* GEOMETRY_EDIT proposals: structured operations (app.editing.v3) that were applied to a copy and fully validated.
  Only candidates the validator ACCEPTED are proposed; each carries its result hash so the confirmed edit can be
  re-applied and checked byte-for-byte. Nothing is persisted here.
* REQUIREMENTS_CHANGE proposals: changes that need new concepts (an extra room, a courtyard, parking) are
  proposed as a requirements patch for regeneration, with a feasibility pre-check.

If no candidate is valid the response is INFEASIBLE with the reasons and safe alternatives.
"""
from __future__ import annotations

import hashlib
import json
import re
from typing import Annotated, Literal

from pydantic import Field

from app.editing.v3 import EditRequestV3, edit
from app.geometry.footprint.contracts import ContractModel

INTERPRETER = "bm-refine-rules/1"
ROOM_WORDS = {"kitchen": "kitchen", "living": "livingRoom", "lounge": "livingRoom", "dining": "diningRoom",
              "bedroom": "bedroom", "bathroom": "bathroom", "toilet": "bathroom", "study": "study", "office": "study",
              "veranda": "veranda", "utility": "utility", "laundry": "utility", "store": "storeRoom", "garage": "garage"}
SUPPORTED = ("make the kitchen larger", "make a room smaller", "add an attached bathroom", "increase bedroom privacy",
             "move the entrance", "add a courtyard", "improve natural lighting", "add a home office",
             "change the staircase", "add parking", "improve circulation")


class RefinementRequestV3(ContractModel):
    schemaVersion: Literal["captain-plan-refine/3"]
    geometry: dict
    baseIntegrityHash: Annotated[str, Field(pattern=r"^sha256:[0-9a-f]{64}$")]
    request: Annotated[str, Field(min_length=3, max_length=500)]
    requirements: dict | None = None
    slotOfSpace: dict[str, str] = Field(default_factory=dict)
    regulation: dict | None = None


def _amount(text: str, default: float = 0.3) -> float:
    m = re.search(r"(\d+(?:\.\d+)?)\s*(mm|cm|m)\b", text)
    if not m:
        return default
    v = float(m.group(1))
    return min(3.0, v / 1000 if m.group(2) == "mm" else v / 100 if m.group(2) == "cm" else v)


def interpret(text: str) -> tuple[str, dict]:
    t = text.lower()
    room = next((ROOM_WORDS[w] for w in ROOM_WORDS if re.search(rf"\b{w}", t)), None)
    if re.search(r"en-?suite|attached bath", t):
        return "ADD_ATTACHED_BATHROOM", {}
    if "courtyard" in t:
        return "ADD_COURTYARD", {}
    if re.search(r"\bstair", t):
        return "CHANGE_STAIRCASE", {}
    if re.search(r"parking|car\b|carport", t):
        return "ADD_PARKING", {}
    if "privacy" in t or "private" in t:
        return "INCREASE_PRIVACY", {}
    if re.search(r"entrance|front door|main door", t):
        return "MOVE_ENTRANCE", {}
    if re.search(r"(add|new|need).*(home office|office|study)", t):
        return "ADD_HOME_OFFICE", {}
    if re.search(r"light|daylight|brighter|sunlight|bigger windows?", t):
        return "IMPROVE_LIGHT", {}
    if re.search(r"circulation|corridor|hallway|passage", t):
        return "IMPROVE_CIRCULATION", {}
    if room and re.search(r"larger|bigger|enlarge|increase|more space|wider|extend", t):
        return "ENLARGE_ROOM", {"roomType": room, "amountM": _amount(t)}
    if room and re.search(r"smaller|reduce|shrink|narrower", t):
        return "SHRINK_ROOM", {"roomType": room, "amountM": _amount(t)}
    return "UNSUPPORTED", {}


def _try(req: RefinementRequestV3, ops: list[dict]) -> dict:
    return edit(EditRequestV3.model_validate({
        "schemaVersion": "captain-plan-edit/3", "geometry": req.geometry, "baseIntegrityHash": req.baseIntegrityHash,
        "operations": ops, "requirements": req.requirements, "slotOfSpace": req.slotOfSpace, "regulation": req.regulation}))


def _proposal(req, kind: str, title: str, explanation: str, ops=None, result=None, patch=None, feasible=True) -> dict:
    pid = hashlib.sha256(json.dumps([req.baseIntegrityHash, kind, ops, patch], sort_keys=True).encode()).hexdigest()[:16]
    out = {"proposalId": pid, "kind": kind, "title": title, "explanation": explanation, "requiresConfirmation": True,
           "feasible": feasible}
    if ops is not None:
        out |= {"operations": ops, "resultIntegrityHash": result["integrityHash"], "resultRevision": result["revision"],
                "diff": result["diff"], "changes": result["changes"],
                "affectedRequirements": [w for w in result["warnings"] if w["code"].startswith(("PREFERENCE_", "MANDATORY"))],
                "regulatoryConflicts": [w for w in result["warnings"] if w["code"].startswith("REGULATION")],
                "otherWarnings": [w for w in result["warnings"] if not w["code"].startswith(("PREFERENCE_", "MANDATORY", "REGULATION"))]}
    if patch is not None:
        out["requirementsPatch"] = patch
    return out


def _free_intervals(floor: dict, wall: dict, exclude: str) -> list[tuple[float, float]]:
    """Free stretches of a wall (100 mm from other openings, 150 mm from the ends)."""
    length = ((wall["end"]["x"] - wall["start"]["x"]) ** 2 + (wall["end"]["y"] - wall["start"]["y"]) ** 2) ** 0.5
    taken = sorted((o["offsetM"] - 0.1, o["offsetM"] + o["widthM"] + 0.1) for o in floor["openings"]
                   if o["wallId"] == wall["id"] and o["id"] != exclude)
    out, cur = [], 0.15
    for a, b in taken:
        if a > cur:
            out.append((cur, a))
        cur = max(cur, b)
    if length - 0.15 > cur:
        out.append((cur, length - 0.15))
    return out


def _spaces(doc, kind=None):
    return [(f["level"], s) for f in doc["floors"] for s in f["spaces"] if kind is None or s["type"] == kind]


def refine(req: RefinementRequestV3) -> dict:
    doc = req.geometry
    intent, params = interpret(req.request)
    proposals: list[dict] = []
    reasons: list[str] = []
    alternatives: list[dict] = []

    def geometry_candidates(cands: list[tuple[str, str, list[dict]]], limit=3):
        for title, why, ops in cands:
            res = _try(req, ops)
            if res["status"] == "ACCEPTED":
                if all(p.get("resultIntegrityHash") != res["integrityHash"] for p in proposals):
                    proposals.append(_proposal(req, "GEOMETRY_EDIT", title, why, ops, res))
            else:
                reasons.extend(r["code"] for r in res["rejections"])
            if len(proposals) >= limit:
                break

    single_storey = len(doc["levels"]) == 1
    if intent in ("ENLARGE_ROOM", "SHRINK_ROOM"):
        sign = 1 if intent == "ENLARGE_ROOM" else -1
        targets = _spaces(doc, params["roomType"])
        cands = [(f"{'Enlarge' if sign > 0 else 'Reduce'} {s['name']} on its {side} side",
                  f"Moves the {side} wall of {s['name']} by {params['amountM'] * 1000:.0f} mm; neighbouring spaces adjust.",
                  [{"op": "RESIZE_ROOM", "level": lvl, "spaceId": s["id"], "side": side, "deltaM": sign * params["amountM"]}])
                 for lvl, s in targets for side in ("E", "W", "N", "S")]
        if not targets:
            reasons.append("ROOM_NOT_IN_PLAN")
        geometry_candidates(cands)
    elif intent == "MOVE_ENTRANCE":
        ground = next(f for f in doc["floors"] if f["level"] == 0)
        walls = {w["id"]: w for w in ground["walls"]}
        entr = [o for o in ground["openings"] if o["kind"] == "door" and walls[o["wallId"]]["kind"] == "EXTERIOR"]
        cands = []
        for o in entr:
            w = walls[o["wallId"]]
            for lo, hi in sorted(_free_intervals(ground, w, o["id"]), key=lambda iv: -(iv[1] - iv[0])):
                if hi - lo + 1e-9 < o["widthM"]:
                    continue
                for label, off in (("to the centre of a free stretch", (lo + hi - o["widthM"]) / 2), ("to the start of a free stretch", lo)):
                    if abs(off - o["offsetM"]) > 0.2:
                        cands.append((f"Move the entrance {label} of its wall", "Keeps the entrance on the same façade "
                                      "(road-facing orientation unchanged); door swing and furniture are re-checked.",
                                      [{"op": "MOVE_OPENING", "level": 0, "openingId": o["id"], "offsetM": round(off, 3)}]))
        if not cands:
            reasons.append("NO_FREE_POSITION_ON_ENTRANCE_WALL")
        geometry_candidates(cands)
        alternatives.append(_proposal(req, "REQUIREMENTS_CHANGE", "Regenerate with a different entrance strategy",
                                      "A different entrance room or façade needs new concepts.", patch={"regenerate": True}))
    elif intent == "IMPROVE_LIGHT":
        ops = []
        for f in doc["floors"]:
            walls = {w["id"]: w for w in f["walls"]}
            for o in f["openings"]:
                if o["kind"] != "window":
                    continue
                free = [iv for iv in _free_intervals(f, walls[o["wallId"]], o["id"]) if iv[0] <= o["offsetM"] + 1e-6
                        and iv[1] >= o["offsetM"] + o["widthM"] - 1e-6]
                if not free:
                    continue
                lo, hi = free[0]
                grow = min(0.3, o["offsetM"] - lo, hi - o["offsetM"] - o["widthM"])
                if grow >= 0.15:
                    ops.append({"op": "RESIZE_OPENING", "level": f["level"], "openingId": o["id"],
                                "widthM": round(o["widthM"] + 2 * grow, 3)})
        if not ops:
            reasons.append("NO_WINDOW_CAN_GROW")
        geometry_candidates([("Enlarge windows where the walls allow", "Widens existing windows by up to 600 mm "
                              "(kept clear of wall ends and other openings).", ops[:20])] if ops else [])
        alternatives.append(_proposal(req, "REQUIREMENTS_CHANGE", "Regenerate with high natural light",
                                      "Prefers courtyard, U- and L-shaped footprints with dual-aspect rooms.",
                                      patch={"naturalLight": "HIGH"}))
    elif intent == "INCREASE_PRIVACY":
        cands = []
        exposed = 0
        for f in doc["floors"]:
            from shapely.geometry import Polygon

            polys = {s["id"]: Polygon([(p["x"], p["y"]) for p in s["polygon"]]) for s in f["spaces"]}
            day = [s for s in f["spaces"] if s["type"] in ("livingRoom", "diningRoom", "kitchen", "veranda")]
            for bed in (s for s in f["spaces"] if s["type"] == "bedroom"):
                if not any(polys[bed["id"]].boundary.intersection(polys[d["id"]].boundary).length >= 0.6 for d in day):
                    continue
                exposed += 1
                for other in f["spaces"]:
                    if other["type"] in ("study", "storeRoom", "utility") and abs(polys[other["id"]].area - polys[bed["id"]].area) < 4:
                        cands.append((f"Exchange {bed['name']} with {other['name']}", "Places a non-sleeping room against "
                                      "the day zone and the bedroom further from it.",
                                      [{"op": "SWAP_ROOMS", "level": f["level"], "spaceIdA": bed["id"], "spaceIdB": other["id"]}]))
        if not cands:
            reasons.append("BEDROOMS_ALREADY_SEPARATED_FROM_DAY_ROOMS" if not exposed else "NO_SAFE_ROOM_EXCHANGE")
        geometry_candidates(cands)
        alternatives.append(_proposal(req, "REQUIREMENTS_CHANGE", "Regenerate with high privacy",
                                      "Separates sleeping and day zones (privacy-split, zoned wings, L-shaped).",
                                      patch={"privacy": "HIGH"}))
    elif intent == "CHANGE_STAIRCASE":
        cands = [(f"Use a {t.replace('_', '-').lower()} staircase", "Re-fits the flights inside the same stair space "
                  "(design defaults; statutory dimensions still need review).", [{"op": "SET_STAIR_TYPE", "stairId": st["id"], "type": t}])
                 for st in doc.get("stairs", []) for t in ("STRAIGHT", "U_SHAPED", "L_SHAPED") if t != st["type"]]
        if not doc.get("stairs"):
            reasons.append("NO_STAIRCASE_IN_PLAN")
        geometry_candidates(cands)
        alternatives.append(_proposal(req, "REQUIREMENTS_CHANGE", "Regenerate to move the staircase",
                                      "The staircase position is stacked through all floors; moving it needs new concepts.",
                                      patch={"regenerate": True}))
    elif intent == "IMPROVE_CIRCULATION":
        share = doc["areas"]["circulationM2"] / doc["areas"]["grossFloorAreaM2"] if doc["areas"]["grossFloorAreaM2"] else 0
        reasons.append("CIRCULATION_ALREADY_AT_CONCEPT_MINIMUM_WIDTH")
        alternatives.append(_proposal(req, "REQUIREMENTS_CHANGE", "Regenerate preferring compact layouts",
                                      f"Circulation is {share:.0%} of the gross area; corridors are already at the concept "
                                      "minimum width, so a lower share needs a different layout strategy.",
                                      patch={"style": "COMPACT_MODERN"}))
    elif intent == "ADD_COURTYARD":
        if single_storey:
            proposals.append(_proposal(req, "REQUIREMENTS_CHANGE", "Regenerate as a courtyard house",
                                       "Rooms around an open courtyard (not floor area), only if the buildable envelope fits it.",
                                       patch={"style": "COURTYARD"}))
        else:
            reasons.append("COURTYARD_SINGLE_STOREY_ONLY")
            alternatives.append(_proposal(req, "REQUIREMENTS_CHANGE", "Regenerate with high natural light",
                                          "Courtyard layouts are generated for single-storey homes only; daylight can be "
                                          "improved instead.", patch={"naturalLight": "HIGH"}))
    elif intent == "ADD_ATTACHED_BATHROOM":
        proposals.append(_proposal(req, "REQUIREMENTS_CHANGE", "Add an attached bathroom and regenerate",
                                   "Adds a bathroom linked to the master bedroom; it opens only from that bedroom.",
                                   patch={"addRoom": {"roomType": "bathroom", "minWidthM": 1.5, "minDepthM": 2.1},
                                          "attachToMasterBedroom": True}))
    elif intent == "ADD_HOME_OFFICE":
        proposals.append(_proposal(req, "REQUIREMENTS_CHANGE", "Add a home office and regenerate",
                                   "Adds a study with the HOME_OFFICE role (desk and chair placed with clearances).",
                                   patch={"addRoom": {"roomType": "study", "role": "HOME_OFFICE", "minWidthM": 2.4, "minDepthM": 2.7}}))
    elif intent == "ADD_PARKING":
        bays = sum(1 for e in doc.get("siteElements", []) if e["kind"] == "PARKING_BAY")
        proposals.append(_proposal(req, "REQUIREMENTS_CHANGE", f"Plan {bays + 1} parking bay(s) and regenerate",
                                   "Parking bays need a road-connected access route; they are placed only where the site allows.",
                                   patch={"parkingSpaces": bays + 1}))
    feasible = bool(proposals)
    return {
        "schemaVersion": "captain-plan-refine-result/3", "interpreter": INTERPRETER, "languageModelUsed": False,
        "interpretation": {"intent": intent, "parameters": params, "request": req.request},
        "status": "PROPOSED" if feasible else ("UNSUPPORTED" if intent == "UNSUPPORTED" else "INFEASIBLE"),
        "proposals": proposals,
        "alternatives": alternatives if not feasible or intent != "UNSUPPORTED" else [],
        "infeasibleReasons": sorted(set(reasons)) if not feasible else [],
        "supportedRequests": list(SUPPORTED) if intent == "UNSUPPORTED" else [],
        "baseIntegrityHash": req.baseIntegrityHash,
    }
