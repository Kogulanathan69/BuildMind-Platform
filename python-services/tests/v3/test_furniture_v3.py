"""Furniture/fixture placement and independent clearance validation (WP04)."""
import copy

import pytest

from app.geometry.furniture_v3 import validate_furniture
from tests.v3.test_architecture_v3 import HOUSE, run


@pytest.fixture(scope="module")
def doc():
    result = run(prog=HOUSE + [("study", 2.7, 2.7)])
    assert result["outcome"] == "SUCCESS"
    return result


def geometry(doc, i=0):
    return copy.deepcopy(doc["v3"]["alternatives"][i]["geometryV3"])


def room(g, kind):
    f = g["floors"][0]
    return f, next(s for s in f["spaces"] if s["type"] == kind)


def test_generated_layouts_place_functional_sets_and_pass(doc):
    for a in doc["v3"]["alternatives"]:
        assert a["furnitureValidation"]["passed"], a["furnitureValidation"]["issues"]
        items = {f["item"] for fl in a["geometryV3"]["floors"] for f in fl["furniture"]}
        assert {"doubleBed", "wardrobe", "sofa", "diningTable", "diningChair", "kitchenCounter", "sink", "stove",
                "refrigerator", "toilet", "washbasin", "desk", "deskChair"} <= items


def test_furniture_never_enters_exterior_wall_thickness(doc):
    from shapely.geometry import LineString, box

    for a in doc["v3"]["alternatives"]:
        for f in a["geometryV3"]["floors"]:
            for w in f["walls"]:
                body = LineString([(w["start"]["x"], w["start"]["y"]), (w["end"]["x"], w["end"]["y"])]).buffer(
                    w["thicknessM"] / 2 - 2e-3, cap_style="flat")
                for it in f["furniture"]:
                    assert body.intersection(box(it["x0"], it["y0"], it["x1"], it["y1"])).area < 1e-6


def _add(g, space, item, x0, y0, x1, y1):
    g["floors"][0]["furniture"].append({"spaceId": space["id"], "item": item, "x0": x0, "y0": y0, "x1": x1, "y1": y1})


def test_overlap_and_outside_room_are_detected(doc):
    g = geometry(doc)
    f, bed = room(g, "bedroom")
    existing = next(it for it in f["furniture"] if it["spaceId"] == bed["id"])
    _add(g, bed, "storage", existing["x0"], existing["y0"], existing["x0"] + 0.5, existing["y0"] + 0.4)
    _add(g, bed, "storage", -100, -100, -99, -99)
    codes = validate_furniture(g)["counts"]
    assert codes.get("FURNITURE_OVERLAP") and codes.get("FURNITURE_OUTSIDE_ROOM")


def test_door_swing_collision_is_detected(doc):
    g = geometry(doc)
    f = g["floors"][0]
    walls = {w["id"]: w for w in f["walls"]}
    door = next(o for o in f["openings"] if o["kind"] == "door" and o["swing"]
                and next(s for s in f["spaces"] if s["id"] == o["swing"]["intoSpaceId"])["type"] == "bedroom")
    space = next(s for s in f["spaces"] if s["id"] == door["swing"]["intoSpaceId"])
    w = walls[door["wallId"]]
    from shapely.geometry import LineString, Polygon

    p = LineString([(w["start"]["x"], w["start"]["y"]), (w["end"]["x"], w["end"]["y"])]).interpolate(door["offsetM"] + door["widthM"] / 2)
    c = Polygon([(q["x"], q["y"]) for q in space["polygon"]]).centroid
    x, y = p.x + (0.3 if c.x > p.x + 1e-6 else -0.3 if c.x < p.x - 1e-6 else 0), p.y + (0.3 if c.y > p.y + 1e-6 else -0.3 if c.y < p.y - 1e-6 else 0)
    _add(g, space, "storage", x - 0.1, y - 0.1, x + 0.1, y + 0.1)
    assert validate_furniture(g)["counts"].get("DOOR_SWING_COLLISION")


def test_tall_item_in_front_of_a_window_is_detected(doc):
    g = geometry(doc)
    f = g["floors"][0]
    walls = {w["id"]: w for w in f["walls"]}
    win = next(o for o in f["openings"] if o["kind"] == "window"
               and any(s["type"] == "bedroom" and o["wallId"] in s["wallIds"] for s in f["spaces"]))
    space = next(s for s in f["spaces"] if s["type"] == "bedroom" and win["wallId"] in s["wallIds"])
    w = walls[win["wallId"]]
    from shapely.geometry import LineString, Polygon

    p = LineString([(w["start"]["x"], w["start"]["y"]), (w["end"]["x"], w["end"]["y"])]).interpolate(win["offsetM"] + win["widthM"] / 2)
    c = Polygon([(q["x"], q["y"]) for q in space["polygon"]]).centroid
    dx, dy = (0.25 if c.x > p.x else -0.25) if abs(w["start"]["x"] - w["end"]["x"]) < 1e-9 else 0, \
             (0.25 if c.y > p.y else -0.25) if abs(w["start"]["y"] - w["end"]["y"]) < 1e-9 else 0
    _add(g, space, "wardrobe", p.x + dx - 0.1, p.y + dy - 0.1, p.x + dx + 0.1, p.y + dy + 0.1)
    assert validate_furniture(g)["counts"].get("WINDOW_OBSTRUCTED")


def test_blocked_passage_makes_items_unreachable(doc):
    from shapely.geometry import Polygon

    from app.geometry.furniture_v3 import _door_zones

    g = geometry(doc)
    f, bath = room(g, "bathroom")
    walls = {w["id"]: w for w in f["walls"]}
    x0, y0, x1, y1 = Polygon([(p["x"], p["y"]) for p in bath["polygon"]]).buffer(-0.12).bounds
    zone = _door_zones(f, walls, bath)[0][1].centroid
    f["furniture"] = [it for it in f["furniture"] if it["spaceId"] != bath["id"]]
    # Toilet at the wall opposite the door, a 0.6 m use zone in front of it, then a full-width barrier.
    horizontal_door = min(abs(zone.y - y0), abs(zone.y - y1)) < min(abs(zone.x - x0), abs(zone.x - x1))
    if horizontal_door and zone.y < (y0 + y1) / 2:
        _add(g, bath, "toilet", x0, y1 - 0.7, x0 + 0.4, y1)
        _add(g, bath, "storage", x0, y1 - 1.7, x1, y1 - 1.3)
    elif horizontal_door:
        _add(g, bath, "toilet", x0, y0, x0 + 0.4, y0 + 0.7)
        _add(g, bath, "storage", x0, y0 + 1.3, x1, y0 + 1.7)
    elif zone.x < (x0 + x1) / 2:
        _add(g, bath, "toilet", x1 - 0.7, y0, x1, y0 + 0.4)
        _add(g, bath, "storage", x1 - 1.7, y0, x1 - 1.3, y1)
    else:
        _add(g, bath, "toilet", x0, y0, x0 + 0.7, y0 + 0.4)
        _add(g, bath, "storage", x0 + 1.3, y0, x0 + 1.7, y1)
    issues = validate_furniture(g)["issues"]
    assert any(i["code"] == "ACCESS_OBSTRUCTED" and i["item"] == "toilet" for i in issues), issues


def test_furniture_in_circulation_is_rejected(doc):
    g = geometry(doc)
    f, hall = room(g, "hallway")
    _add(g, hall, "storage", 0, 0, 0.1, 0.1)
    assert validate_furniture(g)["counts"].get("FURNITURE_IN_CIRCULATION") == 1


def test_furniture_conflicts_lower_quality():
    from app.internal.generation_v3 import _furniture_adjusted

    q = {"total": 1.0, "criteria": [{"criterion": k, "score": 1.0, "weight": w, "explanation": ""}
                                    for k, w in __import__("app.architecture.quality_v3", fromlist=["WEIGHTS"]).WEIGHTS.items()]}
    worse = _furniture_adjusted(q, {"issues": [{}] * 3})
    assert worse["total"] < 1.0
