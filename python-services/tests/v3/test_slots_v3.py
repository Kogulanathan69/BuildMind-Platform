"""WP09 / BL-19: authoritative requirement-slot identity through generation, serialisation and editing."""
import copy
import json

import pytest

from app.architecture.slots_v3 import validate_slots
from app.editing.v3 import EditRequestV3, edit
from tests.v3.test_architecture_v3 import HOUSE, run, slots as programme_slots


@pytest.fixture(scope="module")
def generated():
    doc = run(prog=HOUSE)
    assert doc["outcome"] == "SUCCESS"
    return doc


def geometry(doc, i=0):
    return copy.deepcopy(doc["v3"]["alternatives"][i]["geometryV3"])


def spaces(g):
    return [s for f in g["floors"] for s in f["spaces"]]


def test_every_requested_room_is_realised_by_exactly_one_space_that_names_its_slot(generated):
    for alt in generated["v3"]["alternatives"]:
        g = alt["geometryV3"]
        rooms = [s for s in spaces(g) if s["category"] == "ROOM"]
        assert rooms and all(s["slotId"] for s in rooms), "every programme room carries its slot id"
        assert len({s["slotId"] for s in rooms}) == len(rooms), "no slot is realised twice"
        # generated circulation belongs to no requested slot and says so rather than borrowing one
        assert all(s["slotId"] is None for s in spaces(g) if s["category"] != "ROOM")
        report = alt["slotValidation"]
        assert report["passed"] and report["placed"] == report["requested"] == 9 and report["issues"] == []
        assert {r["status"] for r in report["slots"]} <= {"MET", "PARTIAL"}


def test_slot_identity_survives_an_edit_and_a_swap(generated):
    g = geometry(generated)
    beds = [s for s in spaces(g) if s["type"] == "bedroom"]
    before = {s["id"]: s["slotId"] for s in spaces(g) if s["slotId"]}
    res = edit(EditRequestV3.model_validate(json.loads(json.dumps({
        "schemaVersion": "captain-plan-edit/3", "geometry": g, "baseIntegrityHash": g["integrityHash"],
        "operations": [{"op": "RENAME_ROOM", "level": 0, "spaceId": beds[0]["id"], "name": "Guest room"}]}))))
    assert res["status"] == "ACCEPTED"
    after = {s["id"]: s["slotId"] for s in spaces(res["geometry"]) if s["slotId"]}
    assert after == before, "renaming a room never changes which requirement it realises"

    kitchen = next(s for s in spaces(g) if s["type"] == "kitchen")
    dining = next(s for s in spaces(g) if s["type"] == "diningRoom")
    swapped = edit(EditRequestV3.model_validate(json.loads(json.dumps({
        "schemaVersion": "captain-plan-edit/3", "geometry": g, "baseIntegrityHash": g["integrityHash"],
        "operations": [{"op": "SWAP_ROOMS", "level": 0, "spaceIdA": kitchen["id"], "spaceIdB": dining["id"]}]}))))
    if swapped["status"] == "ACCEPTED":
        out = {s["id"]: (s["type"], s["slotId"]) for s in spaces(swapped["geometry"])}
        # the use moves between the two rectangles, and the requirement slot moves with the use
        assert out[kitchen["id"]][0] == "diningRoom" and out[kitchen["id"]][1] == dining["slotId"]
        assert out[dining["id"]][0] == "kitchen" and out[dining["id"]][1] == kitchen["slotId"]


def test_mapping_failures_are_detected_deterministically(generated):
    g = geometry(generated)
    slots = programme_slots(HOUSE)
    assert validate_slots(g, slots)["passed"]

    lost = copy.deepcopy(g)
    victim = next(s for s in spaces(lost) if s["type"] == "bedroom")
    victim["slotId"] = None
    report = validate_slots(lost, slots)
    assert not report["passed"] and [i["code"] for i in report["issues"]] == ["SLOT_NOT_PLACED"]

    doubled = copy.deepcopy(g)
    beds = [s for s in spaces(doubled) if s["type"] == "bedroom"]
    beds[1]["slotId"] = beds[0]["slotId"]
    codes = {i["code"] for i in validate_slots(doubled, slots)["issues"]}
    assert {"SLOT_PLACED_TWICE", "SLOT_NOT_PLACED"} <= codes

    retyped = copy.deepcopy(g)
    next(s for s in spaces(retyped) if s["slotId"])["type"] = "garage"
    assert "SLOT_WRONG_ROOM_TYPE" in {i["code"] for i in validate_slots(retyped, slots)["issues"]}

    foreign = copy.deepcopy(g)
    next(s for s in spaces(foreign) if s["slotId"])["slotId"] = "00000000-0000-0000-0000-0000000009ff"
    codes = {i["code"] for i in validate_slots(foreign, slots)["issues"]}
    assert "SPACE_REFERENCES_UNKNOWN_SLOT" in codes


def test_a_room_shrunk_below_its_requested_minimum_is_reported():
    doc = run(prog=HOUSE)
    g = geometry(doc)
    small = copy.deepcopy(g)
    bed = next(s for s in spaces(small) if s["type"] == "bedroom")
    x0 = min(p["x"] for p in bed["polygon"])
    y0 = min(p["y"] for p in bed["polygon"])
    bed["polygon"] = [{"x": x0, "y": y0}, {"x": x0 + 1.5, "y": y0}, {"x": x0 + 1.5, "y": y0 + 1.5},
                      {"x": x0, "y": y0 + 1.5}, {"x": x0, "y": y0}]
    report = validate_slots(small, programme_slots(HOUSE))
    assert not report["passed"]
    assert [i["code"] for i in report["issues"]] == ["SLOT_BELOW_MINIMUM_SIZE"]


def test_geometry_without_slot_identity_still_validates_as_before(generated):
    """V1/V2 and early V3 revisions carry no slot ids: they are reported as unplaced, never as a crash."""
    legacy = geometry(generated)
    for s in spaces(legacy):
        s.pop("slotId", None)
    report = validate_slots(legacy, programme_slots(HOUSE))
    assert report["placed"] == 0 and all(i["code"] == "SLOT_NOT_PLACED" for i in report["issues"])
