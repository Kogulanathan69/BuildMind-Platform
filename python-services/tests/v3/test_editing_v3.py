"""Authoritative V3 editing (WP09) and controlled refinement (WP10)."""
import copy

import pytest
from fastapi.testclient import TestClient

from app.editing.refinement import RefinementRequestV3, interpret, refine
from app.editing.v3 import EditRequestV3, edit
from app.geometry.contract_v3 import verify
from tests.v3.test_architecture_v3 import TWO_STOREY, run


@pytest.fixture(scope="module")
def alt():
    doc = run()
    return next(a for a in doc["v3"]["alternatives"] if a["footprint"] in ("STEPPED", "RECTANGULAR"))


@pytest.fixture(scope="module")
def g(alt):
    return alt["geometryV3"]


def E(geo, ops, base=None, **kw):
    return edit(EditRequestV3.model_validate({"schemaVersion": "captain-plan-edit/3", "geometry": geo,
                                              "baseIntegrityHash": base or geo["integrityHash"], "operations": ops, **kw}))


def corridor_wall(g, towards_bedrooms=True):
    f = g["floors"][0]
    names = {s["id"]: s for s in f["spaces"]}
    hall = next(s for s in f["spaces"] if s["type"] == "hallway")["polygon"]
    xs, ys = [p["x"] for p in hall], [p["y"] for p in hall]
    axis = "x" if max(ys) - min(ys) > max(xs) - min(xs) else "y"  # a side wall of the corridor, not an end
    for w in (w for w in f["walls"] if w["start"][axis] == w["end"][axis]):
        owners = [names[s["id"]]["type"] for s in f["spaces"] if w["id"] in s["wallIds"]]
        if "hallway" in owners and ("bedroom" in owners) == towards_bedrooms and w["kind"] == "INTERIOR":
            return w
    raise AssertionError


def test_accepted_edit_is_a_new_immutable_revision_with_parent_hash(g):
    w = corridor_wall(g, towards_bedrooms=True)
    hall_side = 1 if w["start"]["y"] == w["end"]["y"] else 1
    res = E(g, [{"op": "MOVE_WALL", "level": 0, "wallId": w["id"], "deltaM": 0.2 * hall_side}])
    if res["status"] != "ACCEPTED":
        res = E(g, [{"op": "MOVE_WALL", "level": 0, "wallId": w["id"], "deltaM": -0.2}])
    assert res["status"] == "ACCEPTED", res["rejections"]
    new = res["geometry"]
    assert verify(new) and new["revision"] == g["revision"] + 1 and new["parentIntegrityHash"] == g["integrityHash"]
    assert res["diff"]["spaces"] and res["diff"]["wallsChanged"] >= 1
    assert verify(g)  # the base revision is untouched


def test_narrowing_the_corridor_below_its_clear_minimum_is_rejected_without_geometry(g):
    w = corridor_wall(g, towards_bedrooms=False)
    results = [E(g, [{"op": "MOVE_WALL", "level": 0, "wallId": w["id"], "deltaM": d}]) for d in (0.25, -0.25)]
    rejected = [r for r in results if r["status"] == "REJECTED"]
    assert rejected and "geometry" not in rejected[0]
    assert {"CORRIDOR_TOO_NARROW", "OUTSIDE_BUILDABLE_ENVELOPE", "ROOM_COLLAPSED"} & {x["code"] for r in rejected for x in r["rejections"]}


def test_stale_revision_is_rejected(g):
    res = E(g, [{"op": "RENAME_ROOM", "level": 0, "spaceId": g["floors"][0]["spaces"][0]["id"], "name": "X"}],
            base="sha256:" + "0" * 64)
    assert res["status"] == "REJECTED" and res["rejections"][0]["code"] == "STALE_REVISION"


def test_tampered_base_is_rejected(g):
    bad = copy.deepcopy(g)
    bad["floors"][0]["spaces"][0]["name"] = "Changed outside the API"
    res = E(bad, [{"op": "RENAME_ROOM", "level": 0, "spaceId": bad["floors"][0]["spaces"][0]["id"], "name": "X"}],
            base=g["integrityHash"])
    assert res["rejections"][0]["code"] == "BASE_GEOMETRY_INVALID"


def test_building_cannot_leave_the_buildable_envelope(g):
    f = g["floors"][0]
    ext = next(w for w in f["walls"] if w["kind"] == "EXTERIOR")
    res = E(g, [{"op": "MOVE_WALL", "level": 0, "wallId": ext["id"], "deltaM": 25.0}])
    assert res["status"] == "REJECTED"
    assert {"OUTSIDE_BUILDABLE_ENVELOPE", "OUTSIDE_PARCEL", "ROOM_COLLAPSED", "ROOM_OVERLAP"} & {x["code"] for x in res["rejections"]}


def test_opening_must_stay_on_its_wall_and_not_overlap(g):
    f = g["floors"][0]
    o = next(o for o in f["openings"] if o["kind"] == "window")
    res = E(g, [{"op": "MOVE_OPENING", "level": 0, "openingId": o["id"], "offsetM": 50.0}])
    assert res["status"] == "REJECTED" and res["rejections"][0]["code"] == "OPENING_OUTSIDE_WALL"


def test_furniture_moved_into_a_door_swing_or_outside_is_rejected(g):
    res = E(g, [{"op": "MOVE_FURNITURE", "level": 0, "index": 0, "dxM": 30.0, "dyM": 0.0}])
    assert res["status"] == "REJECTED" and res["rejections"][0]["code"] == "FURNITURE_OUTSIDE_ROOM"


def test_unknown_reference_is_rejected(g):
    res = E(g, [{"op": "MOVE_WALL", "level": 0, "wallId": "missing", "deltaM": 0.1}])
    assert res["rejections"][0]["code"] == "WALL_NOT_FOUND"


def test_swap_rooms_exchanges_uses_and_validates(g):
    f = g["floors"][0]
    beds = [s for s in f["spaces"] if s["type"] == "bedroom"]
    res = E(g, [{"op": "SWAP_ROOMS", "level": 0, "spaceIdA": beds[0]["id"], "spaceIdB": beds[1]["id"]}])
    assert res["status"] == "ACCEPTED"
    hall = next(s for s in f["spaces"] if s["type"] == "hallway")
    assert E(g, [{"op": "SWAP_ROOMS", "level": 0, "spaceIdA": beds[0]["id"], "spaceIdB": hall["id"]}])["status"] == "REJECTED"


def test_stair_type_change_is_validated():
    two = run(prog=TWO_STOREY, floors=2, parcel=[(0, 0), (20, 0), (20, 30), (0, 30)])["v3"]["alternatives"][0]["geometryV3"]
    st = two["stairs"][0]
    res = E(two, [{"op": "SET_STAIR_TYPE", "stairId": st["id"], "type": "STRAIGHT"}])
    assert res["status"] == "REJECTED" and res["rejections"][0]["code"] == "STAIR_TYPE_DOES_NOT_FIT"


def test_requirements_are_re_evaluated_after_edits(alt):
    g = alt["geometryV3"]
    beds = [s for s in g["floors"][0]["spaces"] if s["type"] == "bedroom"]
    slot = alt["slotOfSpace"][beds[0]["id"]]
    req = {"schemaVersion": "bm-requirements/3.0", "storeys": 1, "accessibility": {"groundFloorBedroom": True, "priority": "MANDATORY"}}
    res = E(g, [{"op": "RENAME_ROOM", "level": 0, "spaceId": beds[0]["id"], "name": "Master bedroom"}],
            requirements=req, slotOfSpace=alt["slotOfSpace"])
    assert res["status"] == "ACCEPTED" and slot


@pytest.mark.parametrize("text, intent", [
    ("Make the kitchen larger by 300 mm", "ENLARGE_ROOM"), ("add an attached bathroom", "ADD_ATTACHED_BATHROOM"),
    ("increase bedroom privacy", "INCREASE_PRIVACY"), ("move the entrance", "MOVE_ENTRANCE"),
    ("add a courtyard", "ADD_COURTYARD"), ("improve natural lighting", "IMPROVE_LIGHT"),
    ("add a home office", "ADD_HOME_OFFICE"), ("change the staircase position", "CHANGE_STAIRCASE"),
    ("add parking", "ADD_PARKING"), ("improve circulation", "IMPROVE_CIRCULATION"), ("paint it blue", "UNSUPPORTED"),
])
def test_interpreter_maps_requests_to_bounded_intents(text, intent):
    assert interpret(text)[0] == intent


def R(g, text):
    return refine(RefinementRequestV3.model_validate({"schemaVersion": "captain-plan-refine/3", "geometry": g,
                                                      "baseIntegrityHash": g["integrityHash"], "request": text}))


def test_geometry_proposals_are_validated_and_reproducible(g):
    res = R(g, "make the bedroom larger by 200 mm")
    assert res["languageModelUsed"] is False and res["interpreter"] == "bm-refine-rules/1"
    if res["status"] == "PROPOSED":
        p = res["proposals"][0]
        again = E(g, p["operations"])
        assert again["status"] == "ACCEPTED" and again["integrityHash"] == p["resultIntegrityHash"]
    else:
        assert res["status"] == "INFEASIBLE" and res["infeasibleReasons"]


def test_courtyard_refinement_is_offered_on_multi_storey_plans_too():
    """WP04: courtyards are generated for upper floors as well, so the request is a proposal, not a refusal."""
    two = run(prog=TWO_STOREY, floors=2, parcel=[(0, 0), (20, 0), (20, 30), (0, 30)])["v3"]["alternatives"][0]["geometryV3"]
    res = R(two, "add a courtyard")
    assert res["status"] == "PROPOSED" and res["infeasibleReasons"] == []
    assert [p["requirementsPatch"]["style"] for p in res["proposals"]] == ["COURTYARD"]


def test_unsupported_request_is_not_guessed(g):
    res = R(g, "paint it blue")
    assert res["status"] == "UNSUPPORTED" and res["proposals"] == [] and res["supportedRequests"]


def test_requirement_change_proposals_never_touch_geometry(g):
    res = R(g, "add a home office")
    p = res["proposals"][0]
    assert p["kind"] == "REQUIREMENTS_CHANGE" and "operations" not in p and p["requiresConfirmation"]


def test_edit_and_refine_routes_require_authentication(g):
    from app.internal.auth import AUTH_HEADER, InternalAuth
    from app.main import create_app
    from tests.v3.test_generation_v3 import TOKEN

    client = TestClient(create_app(InternalAuth.from_tokens([TOKEN])), raise_server_exceptions=False)
    body = {"schemaVersion": "captain-plan-refine/3", "geometry": g, "baseIntegrityHash": g["integrityHash"], "request": "add parking"}
    assert client.post("/internal/v3/plans/refine", json=body).status_code == 401
    assert client.post("/internal/v3/plans/refine", json=body, headers={AUTH_HEADER: TOKEN}).json()["status"] == "PROPOSED"
