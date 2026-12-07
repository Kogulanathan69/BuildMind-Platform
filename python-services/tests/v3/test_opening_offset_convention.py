"""Opening-offset convention: an opening's `offset` is measured along the wall from `wall.start` towards `wall.end`.

Renderers (`along`, the client `pointOnWall`), the editing engine and the opening validators already use this. The furniture generator's
door keep-clear zone (`_swing_square`) and the furniture validator (`_door_zones`) measured it from the lower coordinate instead, so on a
wall stored end-to-start the generator kept the wrong strip clear and the validator looked at the wrong strip, in agreement with each other
and in disagreement with the door that is drawn.
"""
import math

import pytest
from shapely.geometry import LineString, Point, box

from app.geometry.contract_v3 import _swing_square
from app.geometry.furniture_v3 import validate_furniture

OFFSET, WIDTH = 0.5, 0.9


def _along(wall, d):
    (sx, sy), (ex, ey) = (wall["start"]["x"], wall["start"]["y"]), (wall["end"]["x"], wall["end"]["y"])
    length = math.hypot(ex - sx, ey - sy)
    return sx + (ex - sx) * d / length, sy + (ey - sy) * d / length


def _pt(x, y):
    return {"x": x, "y": y}


# wall id -> (start, end, room is on the +side?)  Room is the square [0,5] x [0,4]; each case puts the door on one wall.
CASES = {
    "horizontal-forward": ((0, 0), (5, 0)),
    "horizontal-reversed": ((5, 0), (0, 0)),
    "vertical-forward": ((0, 0), (0, 4)),
    "vertical-reversed": ((0, 4), (0, 0)),
}


def _doc(case, furniture_box):
    (sx, sy), (ex, ey) = CASES[case]
    wall = {"id": "w1", "start": _pt(sx, sy), "end": _pt(ex, ey), "thicknessM": 0.23}
    others = [
        {"id": "w2", "start": _pt(0, 4), "end": _pt(5, 4), "thicknessM": 0.23},
        {"id": "w3", "start": _pt(5, 0), "end": _pt(5, 4), "thicknessM": 0.23},
        {"id": "w4", "start": _pt(0, 0), "end": _pt(5, 0), "thicknessM": 0.23},
        {"id": "w5", "start": _pt(0, 0), "end": _pt(0, 4), "thicknessM": 0.23},
    ]
    others = [w for w in others if not (abs(w["start"]["x"] - wall["start"]["x"]) < 1e-9 and abs(w["end"]["y"] - wall["end"]["y"]) < 1e-9)]
    # keep exactly one door wall: drop the rectangle edge that coincides with it
    edge_ids = {"horizontal-forward": "w4", "horizontal-reversed": "w4", "vertical-forward": "w5", "vertical-reversed": "w5"}
    walls = [wall] + [w for w in [
        {"id": "w2", "start": _pt(0, 4), "end": _pt(5, 4), "thicknessM": 0.23},
        {"id": "w3", "start": _pt(5, 0), "end": _pt(5, 4), "thicknessM": 0.23},
        {"id": "w4", "start": _pt(0, 0), "end": _pt(5, 0), "thicknessM": 0.23},
        {"id": "w5", "start": _pt(0, 0), "end": _pt(0, 4), "thicknessM": 0.23},
    ] if w["id"] != edge_ids[case]]
    space = {"id": "s1", "name": "Room", "category": "ROOM", "wallIds": [w["id"] for w in walls],
             "polygon": [_pt(0, 0), _pt(5, 0), _pt(5, 4), _pt(0, 4)]}
    door = {"id": "d1", "kind": "door", "wallId": "w1", "offsetM": OFFSET, "widthM": WIDTH, "connects": ["s1"],
            "swing": {"intoSpaceId": "s1", "hingeAtOffsetStart": True}}
    x0, y0, x1, y1 = furniture_box
    item = {"spaceId": "s1", "item": "storage", "x0": x0, "y0": y0, "x1": x1, "y1": y1}
    return {"floors": [{"level": 0, "walls": walls, "spaces": [space], "openings": [door], "furniture": [item]}]}, walls[0]


def _swing_box_of_drawn_door(wall, case):
    """Independent of the code under test: the square in front of the door as drawn (offset from wall.start)."""
    a, b = _along(wall, OFFSET), _along(wall, OFFSET + WIDTH)
    if case.startswith("horizontal"):
        return box(min(a[0], b[0]), 0.0, max(a[0], b[0]), WIDTH)
    return box(0.0, min(a[1], b[1]), WIDTH, max(a[1], b[1]))


def _inside(rect, shrink=0.15):
    x0, y0, x1, y1 = rect.bounds
    return (x0 + shrink, y0 + shrink, x1 - shrink, y1 - shrink)


@pytest.mark.parametrize("case", CASES)
def test_validator_sees_furniture_in_the_swing_of_the_door_as_drawn(case):
    _, wall = _doc(case, (0, 0, 0.1, 0.1))
    drawn = _swing_box_of_drawn_door(wall, case)
    doc, _ = _doc(case, _inside(drawn))
    codes = [i["code"] for i in validate_furniture(doc)["issues"]]
    assert "DOOR_SWING_COLLISION" in codes, f"{case}: furniture inside the drawn swing was not reported ({codes})"


@pytest.mark.parametrize("case", CASES)
def test_validator_does_not_flag_the_mirror_strip_where_no_door_is(case):
    _, wall = _doc(case, (0, 0, 0.1, 0.1))
    drawn = _swing_box_of_drawn_door(wall, case)
    # the strip the old (lower-coordinate) reading would have used: mirrored along the wall
    length = 5.0 if case.startswith("horizontal") else 4.0
    lo = length - OFFSET - WIDTH
    mirror = box(lo, 0.0, lo + WIDTH, WIDTH) if case.startswith("horizontal") else box(0.0, lo, WIDTH, lo + WIDTH)
    if mirror.intersects(drawn.buffer(0.05)):
        pytest.skip("mirror strip coincides with the door for this geometry")
    doc, _ = _doc(case, _inside(mirror))
    issues = [i for i in validate_furniture(doc)["issues"] if i["code"] in ("DOOR_SWING_COLLISION", "DOOR_APPROACH_BLOCKED")]
    assert issues == [], f"{case}: reported a collision where there is no door: {issues}"


@pytest.mark.parametrize("case", CASES)
def test_generator_keeps_clear_the_swing_of_the_door_as_drawn(case):
    (sx, sy), (ex, ey) = CASES[case]
    wall = {"start": _pt(sx, sy), "end": _pt(ex, ey)}
    room = (0.0, 0.0, 5.0, 4.0)
    got = box(*_swing_square(wall, OFFSET, WIDTH, room))
    drawn = _swing_box_of_drawn_door({"start": _pt(sx, sy), "end": _pt(ex, ey)}, case)
    assert got.symmetric_difference(drawn).area < 1e-6, f"{case}: generator keep-clear {got.bounds} != drawn door swing {drawn.bounds}"


# ------------------------------------------------------------------ generated packages: both floors, rectangular and irregular land
from tests.v3.test_architecture_v3 import HOUSE, TWO_STOREY, run  # noqa: E402

IRREGULAR = [(6.5768, 30.5632), (0, 7.9437), (27.3537, 0), (36.0593, 22.4344)]
RECTANGULAR = [(0, 0), (20, 0), (20, 30), (0, 30)]


@pytest.mark.parametrize("name, parcel, prog, floors", [
    ("irregular-1", IRREGULAR, HOUSE, 1), ("irregular-2", IRREGULAR, TWO_STOREY, 2),
    ("rectangular-1", RECTANGULAR, HOUSE, 1), ("rectangular-2", RECTANGULAR, TWO_STOREY, 2),
])
def test_generated_furniture_never_stands_in_a_drawn_door_swing(name, parcel, prog, floors):
    result = run(prog=prog, floors=floors, parcel=parcel)
    assert result["outcome"] == "SUCCESS"
    checked = 0
    for alt in result["v3"]["alternatives"]:
        doc = alt["geometryV3"]
        report = validate_furniture(doc)
        assert not [i for i in report["issues"] if i["code"] == "DOOR_SWING_COLLISION"], (name, report["counts"])
        for fl in doc["floors"]:
            walls = {w["id"]: w for w in fl["walls"]}
            spaces = {s["id"]: s for s in fl["spaces"]}
            for o in fl["openings"]:
                if o["kind"] != "door" or not o.get("swing"):
                    continue
                w = walls[o["wallId"]]
                a, b = _along(w, o["offsetM"]), _along(w, o["offsetM"] + o["widthM"])
                space = spaces[o["swing"]["intoSpaceId"]]
                cx, cy = (a[0] + b[0]) / 2, (a[1] + b[1]) / 2
                horizontal = abs(w["start"]["y"] - w["end"]["y"]) < 1e-9
                poly_c = LineString([(p["x"], p["y"]) for p in space["polygon"] + space["polygon"][:1]]).convex_hull.centroid
                sign = 1 if ((poly_c.y > cy) if horizontal else (poly_c.x > cx)) else -1
                d = o["widthM"]
                sq = (box(min(a[0], b[0]), cy, max(a[0], b[0]), cy + sign * d) if horizontal else box(cx, min(a[1], b[1]), cx + sign * d, max(a[1], b[1])))
                for f in fl["furniture"]:
                    if f["spaceId"] == space["id"]:
                        assert box(f["x0"], f["y0"], f["x1"], f["y1"]).intersection(sq).area < 1e-3, (name, o["id"], f["item"])
                checked += 1
    assert checked > 0


def test_irregular_package_really_contains_reversed_door_walls():
    """Guards the scenario: the irregular plan stores its door walls end-to-start, which is what broke the old convention."""
    result = run(prog=HOUSE, floors=1, parcel=IRREGULAR)
    doc = result["v3"]["alternatives"][0]["geometryV3"]
    reversed_walls = 0
    for fl in doc["floors"]:
        walls = {w["id"]: w for w in fl["walls"]}
        for o in fl["openings"]:
            w = walls[o["wallId"]]
            d = (w["end"]["x"] - w["start"]["x"]) if abs(w["start"]["y"] - w["end"]["y"]) < 1e-9 else (w["end"]["y"] - w["start"]["y"])
            reversed_walls += d < 0
    assert reversed_walls > 0


@pytest.mark.xfail(strict=True, reason="Open finding, needs separate approval: the furniture generator reserves only the swing square of the room the door "
                   "opens into; the 0.6 m approach strip on the other side is not reserved, so a counter can stand at the door mouth.")
@pytest.mark.parametrize("parcel", [RECTANGULAR, IRREGULAR], ids=["rectangular", "irregular"])
def test_generated_furniture_leaves_the_door_approach_strip_free(parcel):
    result = run(prog=HOUSE, floors=1, parcel=parcel)
    for alt in result["v3"]["alternatives"]:
        assert not [i for i in validate_furniture(alt["geometryV3"])["issues"] if i["code"] == "DOOR_APPROACH_BLOCKED"]
