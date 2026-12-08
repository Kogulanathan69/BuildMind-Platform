"""Zoned residential layouts (compact / balanced / spacious): proportions, circulation, access and diversity.

Regulatory values come only from the SYNTHETIC fixture (tests/v3/fixtures.py).
"""
import json
from types import SimpleNamespace as NS
from uuid import UUID

import pytest
from shapely.geometry import Polygon, box
from shapely.ops import unary_union

from app.architecture.assessment import adjacency_signature, circulation_problems, plan_metrics, topology_distance
from app.architecture.engine import ALL_STRATEGIES, EnginePreferences, generate_concepts

ZONED = ("compact", "balanced", "spacious")
LIVING, DINING, KITCHEN = ("livingRoom", 3.6, 3.6), ("diningRoom", 2.7, 3.0), ("kitchen", 2.4, 2.7)
BED, BATH, STAIR = ("bedroom", 3.0, 3.0), ("bathroom", 1.5, 2.1), ("staircase", 2.4, 3.6)
THREE = [LIVING, DINING, KITCHEN, BED, BED, BED, BATH, BATH]
FOUR = THREE + [BED, BATH, ("study", 2.4, 2.7), ("utility", 1.5, 1.8), ("veranda", 2.4, 1.8)]
TWO = [LIVING, DINING, KITCHEN, BED, BED, BATH]
STOREYS = [(*LIVING, 0), (*DINING, 0), (*KITCHEN, 0), (*BED, 0), (*BATH, 0), (*STAIR, 0),
           (*STAIR, 1), (*BED, 1), (*BED, 1), (*BED, 1), (*BATH, 1), (*BATH, 1)]
PROGRAMMES = {"two": TWO, "three": THREE, "four": FOUR}


def slots(prog):
    return [NS(slotId=UUID(int=0x300 + i), roomType=p[0], floorLevel=p[3] if len(p) > 3 else 0,
               dimensions=NS(minWidthM=p[1], minDepthM=p[2], maxWidthM=None, maxDepthM=None)) for i, p in enumerate(prog)]


def engine(prog, site=(36, 26), **prefs):
    return generate_concepts(slots=slots(prog), buildable=box(0, 0, *site),
                             id_factory=lambda s: (lambda *p: "-".join(map(str, (s,) + p))),
                             preferences=EnginePreferences(strategies=ALL_STRATEGIES, **prefs))


def poly(room):
    return Polygon([(p["x"], p["y"]) for p in room["polygon"]])


def size(floor):
    x0, y0, x1, y1 = unary_union([poly(r) for r in floor["rooms"]]).bounds
    return x1 - x0, y1 - y0


def doors(floor):
    """Pairs of room types (or one for an outside door) joined by each door."""
    by_wall = {}
    for r in floor["rooms"]:
        for w in r["wallIds"]:
            by_wall.setdefault(w, []).append(r)
    return [by_wall[o["wallId"]] for o in floor["openings"] if o["type"] == "door"]


@pytest.fixture(scope="module", params=sorted(PROGRAMMES))
def result(request):
    return PROGRAMMES[request.param], engine(PROGRAMMES[request.param])


def test_the_three_alternatives_are_the_zoned_layouts(result):
    _, r = result
    assert [c.strategy for c in r.concepts] == list(ZONED), r.rejected


def test_buildings_are_not_elongated_and_corridors_are_short(result):
    _, r = result
    for c in r.concepts:
        floor = c.floors[0]
        w, d = size(floor)
        assert max(w, d) / min(w, d) <= 1.7, (c.strategy, w, d)
        halls = [x for x in floor["rooms"] if x["type"] == "hallway"]
        for hall in halls:
            x0, y0, x1, y1 = poly(hall).bounds
            assert max(x1 - x0, y1 - y0) <= 0.75 * max(w, d), c.strategy
        assert plan_metrics({"floors": c.floors}).circulation_share <= 0.15, c.strategy


def test_rooms_have_practical_proportions_and_keep_the_programme(result):
    prog, r = result
    for c in r.concepts:
        floor = c.floors[0]
        rooms = [x for x in floor["rooms"] if x["type"] != "hallway"]
        assert sorted(x["type"] for x in rooms) == sorted(p[0] for p in prog), c.strategy
        for room in rooms:
            x0, y0, x1, y1 = poly(room).bounds
            short, long_ = sorted((x1 - x0, y1 - y0))
            minimum = next(p for p in prog if p[0] == room["type"])
            assert short + 1e-6 >= min(minimum[1:3]) and long_ + 1e-6 >= max(minimum[1:3]), (c.strategy, room["name"])
            if room["type"] in ("livingRoom", "bedroom", "diningRoom", "kitchen", "study"):
                assert long_ / short <= 2.0, (c.strategy, room["name"], short, long_)


def test_every_room_is_reached_sensibly_and_habitable_rooms_have_windows(result):
    _, r = result
    for c in r.concepts:
        assert circulation_problems({"floors": c.floors})[0] == [], c.strategy
        assert "ROOM_WITHOUT_EXTERNAL_WINDOW" not in c.warnings, c.strategy
        for sides in doors(c.floors[0]):
            kinds = {x["type"] for x in sides}
            # a bedroom is never entered from the kitchen, and a bathroom never from the kitchen or dining table
            assert not ({"bedroom", "kitchen"} <= kinds), c.strategy
            assert not ("bathroom" in kinds and kinds & {"kitchen", "diningRoom"} and c.strategy != "spacious"), c.strategy


def test_alternatives_differ_in_circulation_and_arrangement(result):
    _, r = result
    by = {c.strategy: c for c in r.concepts}
    assert not any(x["type"] == "hallway" for x in by["spacious"].floors[0]["rooms"])
    for strategy in ("compact", "balanced"):
        assert any(x["type"] == "hallway" for x in by[strategy].floors[0]["rooms"])
    assert by["spacious"].grossM2 > by["compact"].grossM2
    for a, b in (("compact", "balanced"), ("balanced", "spacious"), ("compact", "spacious")):
        assert topology_distance(by[a].signature, by[b].signature) >= 4, (a, b)


def test_outer_walls_stay_inside_an_irregular_buildable_area():
    buildable = Polygon([(0, 0), (24, 0), (27, 15), (14, 24), (0, 21)])
    r = generate_concepts(slots=slots(THREE), buildable=buildable, id_factory=lambda s: (lambda *p: "-".join(map(str, (s,) + p))),
                          preferences=EnginePreferences(strategies=ALL_STRATEGIES))
    assert len(r.concepts) == 3, r.rejected
    for c in r.concepts:
        outline = unary_union([poly(x) for x in c.floors[0]["rooms"]]).buffer(0.115, join_style="mitre")
        assert buildable.buffer(1e-6).covers(outline), c.strategy


def test_attached_bathroom_stays_attached_in_zoned_layouts():
    pairs = ((str(UUID(int=0x306)), str(UUID(int=0x303))),)
    r = engine(THREE, ensuites=pairs)
    for c in r.concepts:
        floor = c.floors[0]
        bath = next(x for x in floor["rooms"] if c.slot_of_room.get(x["id"]) == pairs[0][0])
        mine = [{y["type"] for y in sides} for sides in doors(floor) if bath in sides]
        assert mine == [{"bathroom", "bedroom"}], c.strategy


def test_two_storeys_stack_the_stair_and_support_the_upper_floor():
    r = engine(STOREYS, site=(18, 20))
    zoned = [c for c in r.concepts if c.strategy in ("compact", "balanced")]
    assert len(zoned) == 2, r.rejected
    for c in zoned:
        ground, upper = sorted(c.floors, key=lambda f: f["level"])
        stair = lambda f: next(poly(x) for x in f["rooms"] if x["type"] == "staircase")  # noqa: E731
        assert stair(ground).equals_exact(stair(upper), 1e-6), c.strategy
        shape = lambda f: unary_union([poly(x) for x in f["rooms"]])  # noqa: E731
        assert shape(ground).buffer(1e-6).covers(shape(upper)), c.strategy
        assert circulation_problems({"floors": c.floors})[0] == [], c.strategy
    assert topology_distance(adjacency_signature({"floors": zoned[0].floors}),
                             adjacency_signature({"floors": zoned[1].floors})) >= 4


def test_quality_score_penalises_a_long_thin_single_file_house():
    from app.architecture.quality_v3 import score

    r = engine(FOUR, site=(40, 40))
    single_file = next(c for c in r.ranked if c.strategy == "linear-gallery")
    zoned = next(c for c in r.ranked if c.strategy == "balanced")

    def total(c):
        return score(c.floors, furniture_missing=c.furniture_missing, furniture_required=c.furniture_required,
                     requirements_score=1.0, entrance_road_facing=True, envelope_area_m2=1600.0,
                     footprint=c.footprint)["total"]

    assert total(single_file) <= 0.70
    assert total(zoned) >= total(single_file) + 0.15
    # a corridor that turns a corner is judged by its whole walk, not by one side of its bounding box
    wings = next(c for c in r.ranked if c.strategy == "l-shaped-wings")
    assert total(wings) <= total(zoned) - 0.1


def test_the_full_v3_run_offers_the_zoned_layouts_with_valid_geometry():
    from app.geometry.contract_v3 import verify
    from app.internal.generation_v3 import GenerationRunRequestV3, run_generation_v3
    from tests.v3.test_generation_v3 import payload

    p = payload(programme=THREE, parcel=[(0, 0), (40, 0), (40, 30), (0, 30)])
    doc = run_generation_v3(GenerationRunRequestV3.model_validate_json(json.dumps(p)))
    assert doc["outcome"] == "SUCCESS", doc["v3"]
    assert [a["strategy"] for a in doc["v3"]["alternatives"]] == list(ZONED)
    assert all(verify(a["geometryV3"]) for a in doc["v3"]["alternatives"])


def test_a_small_programme_without_a_dining_room_still_gets_zoned_layouts():
    # So few rooms leave front/back and side-by-side with the same adjacencies: one of the two is then
    # rejected as not distinct, and a different strategy is offered in its place.
    r = engine([LIVING, KITCHEN, BED, BED, BATH], site=(16, 24))
    assert len(r.concepts) == 3 and {"compact", "spacious"} <= {c.strategy for c in r.concepts}, r.rejected
    for c in r.concepts:
        assert circulation_problems({"floors": c.floors})[0] == [], c.strategy


def test_every_zoned_alternative_can_still_be_edited_in_the_design_studio():
    from app.editing.v3 import EditRequestV3, edit
    from app.geometry.contract_v3 import verify
    from app.internal.generation_v3 import GenerationRunRequestV3, run_generation_v3
    from tests.v3.test_generation_v3 import payload

    p = payload(programme=THREE, parcel=[(0, 0), (40, 0), (40, 30), (0, 30)])
    doc = run_generation_v3(GenerationRunRequestV3.model_validate_json(json.dumps(p)))
    for alt in doc["v3"]["alternatives"]:
        geo = alt["geometryV3"]
        accepted = 0
        for wall in (w for w in geo["floors"][0]["walls"] if w["kind"] == "INTERIOR"):
            for delta in (0.1, -0.1):
                res = edit(EditRequestV3.model_validate({
                    "schemaVersion": "captain-plan-edit/3", "geometry": geo, "baseIntegrityHash": geo["integrityHash"],
                    "operations": [{"op": "MOVE_WALL", "level": 0, "wallId": wall["id"], "deltaM": delta}]}))
                if res["status"] == "ACCEPTED":
                    accepted += 1
                    assert verify(res["geometry"])
            if accepted:
                break
        assert accepted, alt["strategy"]
