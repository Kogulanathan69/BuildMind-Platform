"""Architectural intelligence v2: acceptance scenarios A-F and engine unit tests.

The legacy regression fixture reproduces the live defect geometrically (room bounds only, no customer data):
six rooms spread over an 18 x 15.5 m exterior wall envelope with 44.25 m2 of named rooms.
"""
import time
from types import SimpleNamespace as NS
from uuid import UUID, uuid4

import pytest
from shapely.geometry import Polygon, box

from app.architecture.assessment import (
    adjacency_signature, assess_quality, legacy_envelope_metrics, meaningfully_distinct, plan_metrics,
)
from app.architecture.engine import generate_concepts
from app.architecture.furniture import furnish
from app.architecture.planner import Rect, plan_floors
from app.architecture.program import DesignDefaults, build_programme
from app.architecture.walls import build_walls, check_wall_network
from app.internal.generation import ExtendedGenerationRunRequest, GenerationRunRequest, run_generation

FRAME = {"type": "localCartesian", "unit": "m", "origin": {"x": 0.0, "y": 0.0}, "xDirection": "right", "yDirection": "up"}
REVIEWER = "00000000-0000-4000-8000-0000000000a4"


def _slot(room_type, w, d, level=0, index=0):
    return NS(slotId=UUID(int=hash((room_type, level, index)) & ((1 << 120) - 1) | 1), roomType=room_type,
              dimensions=NS(minWidthM=w, minDepthM=d, maxWidthM=None, maxDepthM=None), floorLevel=level)


def _ids(strategy):
    return lambda *parts: str(uuid4())


SCENARIO_A = [_slot("bedroom", 3, 3, 0, 1), _slot("bedroom", 3, 3, 0, 2), _slot("livingRoom", 4, 3),
              _slot("kitchen", 2.5, 2.5), _slot("bathroom", 2, 2, 0, 1), _slot("bathroom", 2, 2, 0, 2)]
BUILDABLE_20x30 = box(2, 2, 18, 28)  # synthetic 2 m setbacks on a 20 x 30 m parcel


def _legacy_defect_geometry():
    bounds = {  # Bathroom 1, Bedroom 1, Living, Bathroom 2, Kitchen, Bedroom 2 (live candidate 1, approx.)
        "bathroom-1": (1.5, 3, 3.5, 5), "bedroom-1": (1, 10.5, 4, 13.5), "livingRoom": (15, 13.5, 19, 16.5),
        "bathroom-2": (1.5, 1, 3.5, 3), "kitchen": (1.5, 5, 4, 7.5), "bedroom-2": (1, 7.5, 4, 10.5),
    }
    rooms, walls = [], []
    for name, (x0, y0, x1, y1) in bounds.items():
        ring = [(x0, y0), (x1, y0), (x1, y1), (x0, y1), (x0, y0)]
        ids = []
        for i in range(4):
            wid = str(uuid4())
            ids.append(wid)
            walls.append({"id": wid, "start": {"x": ring[i][0], "y": ring[i][1]}, "end": {"x": ring[i + 1][0], "y": ring[i + 1][1]}, "thickness": 0.1})
        rooms.append({"id": str(uuid4()), "name": name, "type": name.split("-")[0], "polygon": [{"x": x, "y": y} for x, y in ring], "wallIds": ids})
    env = [(1, 1), (19, 1), (19, 16.5), (1, 16.5), (1, 1)]
    for i in range(4):
        walls.append({"id": str(uuid4()), "start": {"x": env[i][0], "y": env[i][1]}, "end": {"x": env[i + 1][0], "y": env[i + 1][1]}, "thickness": 0.1})
    return {"floors": [{"id": str(uuid4()), "level": 0, "rooms": rooms, "walls": walls, "openings": []}]}


def _translated(geometry, dy):
    import copy
    moved = copy.deepcopy(geometry)
    for floor in moved["floors"]:
        for room in floor["rooms"]:
            room["id"] = str(uuid4())
            for p in room["polygon"]:
                p["y"] += dy
        for wall in floor["walls"]:
            wall["start"]["y"] += dy
            wall["end"]["y"] += dy
    return moved


def _rooms(concept, level=0):
    floor = next(f for f in concept.floors if f["level"] == level)
    return floor


# ------------------------------------------------------------------ Scenario A: live defect regression
def test_legacy_defect_fixture_reproduces_84_percent_residual_envelope():
    envelope, named = legacy_envelope_metrics(_legacy_defect_geometry()["floors"][0])
    assert envelope == pytest.approx(279.0) and named == pytest.approx(44.25)
    assert (envelope - named) / envelope == pytest.approx(0.841, abs=1e-3)


def test_legacy_defect_fails_the_new_quality_gate():
    report = assess_quality(_legacy_defect_geometry())
    assert "UNASSIGNED_ENCLOSED_SPACE" in report.blocking


def test_legacy_translated_alternatives_are_not_distinct():
    base = _legacy_defect_geometry()
    assert not meaningfully_distinct(base, _translated(base, 1.0))
    assert not meaningfully_distinct(base, _translated(base, -0.5))
    assert adjacency_signature(base) == adjacency_signature(_translated(base, 3.0))


def test_scenario_a_two_bedroom_home_is_coherent():
    result = generate_concepts(slots=SCENARIO_A, buildable=BUILDABLE_20x30, id_factory=_ids)
    assert result.failure is None and len(result.concepts) == 3
    for concept in result.concepts:
        geometry = {"floors": concept.floors}
        m = plan_metrics(geometry)
        assert m.unassignedM2 < 1e-6                      # no residual enclosed space
        assert 70 <= m.grossFloorAreaM2 <= 130             # a house sized to the programme, not the land
        assert m.net_to_gross >= 0.62
        assert m.circulationM2 > 0 and m.circulation_share <= 0.25  # intentional corridor
        floor = concept.floors[0]
        types = sorted(r["type"] for r in floor["rooms"])
        assert types.count("bedroom") == 2 and types.count("bathroom") == 2 and types.count("hallway") == 1
        assert "ROOM_WITHOUT_EXTERNAL_WINDOW" not in concept.warnings
        assert concept.quality.blocking == []
    # meaningfully different, pairwise
    a, b, c = (({"floors": x.floors}) for x in result.concepts)
    assert meaningfully_distinct(a, b) and meaningfully_distinct(a, c) and meaningfully_distinct(b, c)


def test_scenario_a_rooms_meet_customer_minimums_and_furniture():
    result = generate_concepts(slots=SCENARIO_A, buildable=BUILDABLE_20x30, id_factory=_ids)
    for concept in result.concepts:
        for room in concept.floors[0]["rooms"]:
            xs = [p["x"] for p in room["polygon"]]
            ys = [p["y"] for p in room["polygon"]]
            short, long_ = sorted((max(xs) - min(xs), max(ys) - min(ys)))
            minimum = {"bedroom": (3, 3), "livingRoom": (3, 4), "kitchen": (2.5, 2.5), "bathroom": (2, 2)}.get(room["type"])
            if minimum:
                assert short + 1e-6 >= min(minimum) and long_ + 1e-6 >= max(minimum)
        assert "FURNITURE_LAYOUT_INCOMPLETE" not in concept.warnings


def test_walls_are_canonical_and_classified():
    result = generate_concepts(slots=SCENARIO_A, buildable=BUILDABLE_20x30, id_factory=_ids)
    floor = result.concepts[0].floors[0]
    keys = [tuple(sorted(((w["start"]["x"], w["start"]["y"]), (w["end"]["x"], w["end"]["y"])))) for w in floor["walls"]]
    assert len(keys) == len(set(keys))                    # no coincident duplicates
    usage = {}
    for room in floor["rooms"]:
        for wid in room["wallIds"]:
            usage[wid] = usage.get(wid, 0) + 1
    assert set(usage) == {w["id"] for w in floor["walls"]}  # every wall bounds a space
    assert max(usage.values()) == 2                       # shared walls are shared, never tripled
    thickness = {w["id"]: w["thickness"] for w in floor["walls"]}
    assert all(thickness[w] == DesignDefaults().interiorWallM for w, n in usage.items() if n == 2)
    assert all(thickness[w] == DesignDefaults().exteriorWallM for w, n in usage.items() if n == 1)


def test_windows_only_on_exterior_walls_and_doors_reach_the_hallway():
    result = generate_concepts(slots=SCENARIO_A, buildable=BUILDABLE_20x30, id_factory=_ids)
    floor = result.concepts[0].floors[0]
    usage = {}
    for room in floor["rooms"]:
        for wid in room["wallIds"]:
            usage.setdefault(wid, []).append(room)
    hallway = next(r for r in floor["rooms"] if r["type"] == "hallway")
    for opening in floor["openings"]:
        sides = usage[opening["wallId"]]
        wall = next(w for w in floor["walls"] if w["id"] == opening["wallId"])
        length = abs(wall["end"]["x"] - wall["start"]["x"]) + abs(wall["end"]["y"] - wall["start"]["y"])
        assert opening["offset"] >= 0 and opening["offset"] + opening["width"] <= length + 1e-9
        if opening["type"] == "window":
            assert len(sides) == 1 and sides[0]["type"] != "hallway"
    door_rooms = {r["id"] for o in floor["openings"] if o["type"] == "door" for r in usage[o["wallId"]]}
    for room in floor["rooms"]:
        if room["type"] != "hallway":
            connects = any(o["type"] == "door" and room in usage[o["wallId"]] and hallway in usage[o["wallId"]] for o in floor["openings"])
            assert connects, room["name"]           # direct access: no bedroom/bathroom pass-through
    assert hallway["id"] in door_rooms
    entrances = [o for o in floor["openings"] if o["type"] == "door" and len(usage[o["wallId"]]) == 1]
    assert len(entrances) == 1


# ------------------------------------------------------------------ Scenario B: family house
def test_scenario_b_family_house_zoning():
    slots = [_slot("bedroom", 3, 3, 0, i) for i in range(3)] + [
        _slot("livingRoom", 4, 3), _slot("kitchen", 2.5, 2.5), _slot("diningRoom", 3, 3),
        _slot("bathroom", 2, 2, 0, 1), _slot("bathroom", 2, 2, 0, 2)]
    result = generate_concepts(slots=slots, buildable=box(0, 0, 18, 22), id_factory=_ids)
    assert result.failure is None and len(result.concepts) == 3
    best = result.concepts[0]
    floor = best.floors[0]
    assert sum(r["type"] == "bedroom" for r in floor["rooms"]) == 3
    assert best.quality.scores["privacy"] >= 0.66
    assert plan_metrics({"floors": best.floors}).unassignedM2 < 1e-6
    # kitchen and dining share a wall in at least one concept (open connection)
    assert any(("diningRoom", "kitchen") in dict(sig[0][1]) for sig in (c.signature for c in result.concepts))


# ------------------------------------------------------------------ Scenario C: two storeys
def test_scenario_c_two_storey_stairs_align_and_upper_floor_is_supported():
    slots = [_slot("livingRoom", 4, 3), _slot("kitchen", 2.5, 2.5), _slot("diningRoom", 3, 3),
             _slot("bathroom", 2, 2, 0, 0), _slot("staircase", 2.4, 2.4, 0),
             _slot("bedroom", 3, 3, 1, 1), _slot("bedroom", 3, 3, 1, 2), _slot("bedroom", 3, 3, 1, 3),
             _slot("bathroom", 2, 2, 1, 1), _slot("staircase", 2.4, 2.4, 1)]
    result = generate_concepts(slots=slots, buildable=box(0, 0, 16, 20), id_factory=_ids)
    assert result.failure is None, result.rejected
    for concept in result.concepts:
        ground, upper = concept.floors
        def poly(floor, kind):
            r = next(r for r in floor["rooms"] if r["type"] == kind)
            return Polygon([(p["x"], p["y"]) for p in r["polygon"]])
        assert poly(ground, "staircase").equals_exact(poly(upper, "staircase"), 1e-6)
        from shapely.ops import unary_union
        g = unary_union([Polygon([(p["x"], p["y"]) for p in r["polygon"]]) for r in ground["rooms"]])
        u = unary_union([Polygon([(p["x"], p["y"]) for p in r["polygon"]]) for r in upper["rooms"]])
        assert g.buffer(1e-6).covers(u)                   # nothing floats outside the ground floor
        m = plan_metrics({"floors": concept.floors})
        assert m.grossFloorAreaM2 == pytest.approx(sum(f.grossM2 for f in m.floors))
        assert m.grossFloorAreaM2 > m.footprintM2


def test_scenario_c_impossible_upper_floor_is_reported():
    slots = [_slot("livingRoom", 3.5, 3), _slot("staircase", 2.4, 2.4, 0)] + [
        _slot("bedroom", 4.5, 4.5, 1, i) for i in range(3)] + [_slot("staircase", 2.4, 2.4, 1)]
    result = generate_concepts(slots=slots, buildable=box(1, 1, 9, 9), id_factory=_ids)
    assert result.concepts == [] and result.failure == "UPPER_FLOOR_LAYOUT_UNSATISFIABLE"


# ------------------------------------------------------------------ Scenario D: irregular land
def test_scenario_d_irregular_parcel_containment():
    parcel = Polygon([(0, 0), (24, 0), (24, 14), (14, 22), (0, 22)])
    hole = box(1, 1, 4, 4)  # e.g. a well that must stay free
    buildable = parcel.buffer(-1.5, join_style="mitre").difference(hole.buffer(1.0))
    result = generate_concepts(slots=SCENARIO_A, buildable=buildable, id_factory=_ids)
    assert result.failure is None
    for concept in result.concepts:
        floor = concept.floors[0]
        from shapely.ops import unary_union
        footprint = unary_union([Polygon([(p["x"], p["y"]) for p in r["polygon"]]) for r in floor["rooms"]])
        outer = footprint.buffer(DesignDefaults().exteriorWallM / 2, join_style="mitre")
        assert buildable.buffer(1e-6).covers(outer)     # wall faces inside, not just rooms
        assert not outer.intersects(hole)


# ------------------------------------------------------------------ Scenario E: restricted land
def test_scenario_e_insufficient_land_returns_no_plans():
    result = generate_concepts(slots=SCENARIO_A, buildable=box(0, 0, 6, 6), id_factory=_ids)
    assert result.concepts == [] and result.failure == "BUILDABLE_AREA_INSUFFICIENT"


def test_scenario_e_through_the_service_is_infeasible_with_no_alternatives():
    request = GenerationRunRequest.model_validate({
        "schemaVersion": "captain-generation-run/1", "syntheticReviewedSetbacks": True,
        "input": {
            "schemaVersion": "m6-generation-input/0.1-draft", "projectId": str(uuid4()),
            "landRevisionId": str(uuid4()), "requirementsRevisionId": str(uuid4()),
            "land": {"schemaVersion": "metric-land/0.1-draft", "coordinateSystem": FRAME,
                     "boundary": {"exterior": [{"x": x, "y": y} for x, y in [(0, 0), (8, 0), (8, 8), (0, 8), (0, 0)]], "holes": []}},
            "roomProgram": {"level": 0, "catalogueVersion": "synthetic-fixture-v1", "rooms": [
                {"slotId": str(UUID(int=0x200 + i)), "roomType": t, "dimensions": {"minWidthM": w, "minDepthM": d}}
                for i, (t, w, d) in enumerate([("bedroom", 3, 3), ("bedroom", 3, 3), ("livingRoom", 4, 3), ("kitchen", 2.5, 2.5), ("bathroom", 2, 2), ("bathroom", 2, 2)])]},
            "adjacencyPreferences": [],
            "regulatoryEvidence": {"status": "REVIEWED", "ruleSetVersion": "synthetic-captain-v1", "gaps": [], "constraints": [
                {"ruleId": f"synthetic-edge-{e}", "type": "setback",
                 "source": {"sourceVersion": "synthetic-source-v1", "sourceLocator": f"fixture/edge/{e}", "jurisdiction": "Synthetic fixture only"},
                 "parcelEdgeIndex": e, "distanceM": 1.0, "applicability": {"status": "APPLICABLE", "basis": "Synthetic scenario"},
                 "reviewedBy": REVIEWER, "reviewReference": "synthetic-review-v1"} for e in range(4)]},
            "seed": 1,
        },
    })
    result = run_generation(request)
    assert result["outcome"] == "INFEASIBLE" and result["alternatives"] == []
    assert result["reasonCode"] == "BUILDABLE_AREA_INSUFFICIENT"


# ------------------------------------------------------------------ Scenario F: diversity
def test_scenario_f_relabelling_same_type_rooms_is_not_diversity():
    result = generate_concepts(slots=SCENARIO_A, buildable=BUILDABLE_20x30, id_factory=_ids)
    import copy
    swapped = copy.deepcopy({"floors": result.concepts[0].floors})
    beds = [r for r in swapped["floors"][0]["rooms"] if r["type"] == "bedroom"]
    beds[0]["name"], beds[1]["name"] = beds[1]["name"], beds[0]["name"]
    beds[0]["id"], beds[1]["id"] = beds[1]["id"], beds[0]["id"]
    assert not meaningfully_distinct({"floors": result.concepts[0].floors}, swapped)


def test_scenario_f_mirrored_layout_is_not_diversity():
    result = generate_concepts(slots=SCENARIO_A, buildable=BUILDABLE_20x30, id_factory=_ids)
    import copy
    mirrored = copy.deepcopy({"floors": result.concepts[0].floors})
    for floor in mirrored["floors"]:
        for room in floor["rooms"]:
            for p in room["polygon"]:
                p["x"] = -p["x"]
    assert not meaningfully_distinct({"floors": result.concepts[0].floors}, mirrored)


def test_scenario_f_topology_change_is_recognised():
    result = generate_concepts(slots=SCENARIO_A, buildable=BUILDABLE_20x30, id_factory=_ids)
    a, b = result.concepts[0], result.concepts[1]
    assert a.signature != b.signature


def test_fewer_than_three_concepts_are_returned_without_padding():
    tiny = [_slot("bedroom", 3, 3), _slot("bathroom", 2, 2)]
    result = generate_concepts(slots=tiny, buildable=BUILDABLE_20x30, id_factory=_ids)
    assert 1 <= len(result.concepts) < 3 and result.failure is None
    assert len({c.signature for c in result.concepts}) == len(result.concepts)


# ------------------------------------------------------------------ engine units
def test_generation_is_deterministic():
    one = generate_concepts(slots=SCENARIO_A, buildable=BUILDABLE_20x30, id_factory=lambda s: (lambda *p: "|".join(map(str, (s, *p)))))
    two = generate_concepts(slots=SCENARIO_A, buildable=BUILDABLE_20x30, id_factory=lambda s: (lambda *p: "|".join(map(str, (s, *p)))))
    assert [c.floors for c in one.concepts] == [c.floors for c in two.concepts]


def test_cancellation_stops_generation():
    result = generate_concepts(slots=SCENARIO_A, buildable=BUILDABLE_20x30, id_factory=_ids, cancelled=lambda: True)
    assert result.concepts == [] and result.failure == "GENERATION_CANCELLED"


def test_generation_is_bounded_in_time():
    start = time.perf_counter()
    generate_concepts(slots=SCENARIO_A, buildable=box(0, 0, 60, 60), id_factory=_ids)
    assert time.perf_counter() - start < 5.0


def test_wall_network_has_no_duplicates_and_closes_the_envelope():
    programme = build_programme(SCENARIO_A)
    for layout in plan_floors("compact-family", programme.floors, DesignDefaults()):
        walls = build_walls(layout)
        assert check_wall_network(layout, walls) == []


def test_room_sizes_are_not_always_the_minimum():
    programme = build_programme(SCENARIO_A)
    living = next(s for s in programme.spaces if s.room_type == "livingRoom")
    assert living.pref_area > 4 * 3                       # preferred, furniture-driven size above the minimum


def test_furniture_avoids_door_swing_and_stays_inside():
    room = Rect(0, 0, 3.0, 3.6)
    swing = Rect(2.1, 0, 3.0, 0.9)
    items, missing = furnish("bedroom", room, 0.06, [swing])
    assert missing == []
    for item in items:
        r = item.rect
        assert r.x0 >= 0.06 - 1e-3 and r.x1 <= 2.94 + 1e-3 and r.y0 >= 0.06 - 1e-3 and r.y1 <= 3.54 + 1e-3
        assert not (r.x0 < swing.x1 and swing.x0 < r.x1 and r.y0 < swing.y1 and swing.y0 < r.y1)


def test_furniture_reports_a_room_too_small():
    _, missing = furnish("bedroom", Rect(0, 0, 1.6, 1.6), 0.06, [])
    assert "singleBed" in missing


def test_service_result_round_trips_contract_with_correct_metrics():
    request = ExtendedGenerationRunRequest.model_validate({
        "schemaVersion": "captain-generation-run/2", "syntheticReviewedSetbacks": True,
        "input": {
            "schemaVersion": "m6-generation-input/0.1-draft", "projectId": str(uuid4()),
            "landRevisionId": str(uuid4()), "requirementsRevisionId": str(uuid4()),
            "land": {"schemaVersion": "metric-land/0.1-draft", "coordinateSystem": FRAME,
                     "boundary": {"exterior": [{"x": x, "y": y} for x, y in [(0, 0), (20, 0), (20, 30), (0, 30), (0, 0)]], "holes": []}},
            "floorCount": 1,
            "roomProgram": {"level": 0, "catalogueVersion": "residential-v2", "rooms": [
                {"slotId": str(UUID(int=0x300 + i)), "roomType": t, "dimensions": {"minWidthM": w, "minDepthM": d}, "floorLevel": 0}
                for i, (t, w, d) in enumerate([("bedroom", 3, 3), ("bedroom", 3, 3), ("livingRoom", 4, 3), ("kitchen", 2.5, 2.5), ("bathroom", 2, 2), ("bathroom", 2, 2)])]},
            "adjacencyPreferences": [],
            "regulatoryEvidence": {"status": "REVIEWED", "ruleSetVersion": "synthetic-captain-v1", "gaps": [], "constraints": [
                {"ruleId": f"synthetic-edge-{e}", "type": "setback",
                 "source": {"sourceVersion": "synthetic-source-v1", "sourceLocator": f"fixture/edge/{e}", "jurisdiction": "Synthetic fixture only"},
                 "parcelEdgeIndex": e, "distanceM": 2.0, "applicability": {"status": "APPLICABLE", "basis": "Synthetic scenario"},
                 "reviewedBy": REVIEWER, "reviewReference": "synthetic-review-v1"} for e in range(4)]},
            "seed": 7,
        },
    })
    result = run_generation(request)
    assert result["outcome"] == "SUCCESS" and result["algorithmVersion"] == "bm-architectural-engine/2"
    for alt in result["alternatives"]:
        m = plan_metrics(alt["geometry"])
        assert alt["metrics"]["floorAreaM2"] == pytest.approx(m.grossFloorAreaM2, abs=0.01)
        assert alt["metrics"]["floorAreaM2"] > m.netRoomM2       # gross is no longer the summed room area
        codes = {d["code"] for d in alt["validation"]["diagnostics"]}
        assert {"SYNTHETIC_REGULATORY_EVIDENCE", "CONCEPT_REQUIRES_PROFESSIONAL_REVIEW", "ARCHITECTURAL_DESIGN_DEFAULTS"} <= codes
        assert "CIRCULATION_IS_RESIDUAL_SPACE" not in codes
        assert alt["validation"]["requirementsMatch"] is True



def test_legacy_engine_rollback_switch(monkeypatch):
    def request():
        return GenerationRunRequest.model_validate({
            "schemaVersion": "captain-generation-run/1", "syntheticReviewedSetbacks": True,
            "input": {
                "schemaVersion": "m6-generation-input/0.1-draft", "projectId": str(UUID(int=0x51)),
                "landRevisionId": str(UUID(int=0x52)), "requirementsRevisionId": str(UUID(int=0x53)),
                "land": {"schemaVersion": "metric-land/0.1-draft", "coordinateSystem": FRAME,
                         "boundary": {"exterior": [{"x": x, "y": y} for x, y in [(0, 0), (20, 0), (20, 30), (0, 30), (0, 0)]], "holes": []}},
                "roomProgram": {"level": 0, "catalogueVersion": "synthetic-fixture-v1", "rooms": [
                    {"slotId": str(UUID(int=0x400 + i)), "roomType": t, "dimensions": {"minWidthM": w, "minDepthM": d}}
                    for i, (t, w, d) in enumerate([("bedroom", 3, 3), ("bedroom", 3, 3), ("livingRoom", 4, 3), ("kitchen", 2.5, 2.5), ("bathroom", 2, 2), ("bathroom", 2, 2)])]},
                "adjacencyPreferences": [],
                "regulatoryEvidence": {"status": "REVIEWED", "ruleSetVersion": "synthetic-captain-v1", "gaps": [], "constraints": [
                    {"ruleId": f"synthetic-edge-{e}", "type": "setback",
                     "source": {"sourceVersion": "synthetic-source-v1", "sourceLocator": f"fixture/edge/{e}", "jurisdiction": "Synthetic fixture only"},
                     "parcelEdgeIndex": e, "distanceM": 1.0, "applicability": {"status": "APPLICABLE", "basis": "Synthetic scenario"},
                     "reviewedBy": REVIEWER, "reviewReference": "synthetic-review-v1"} for e in range(4)]},
                "seed": 3,
            },
        })
    assert run_generation(request())["algorithmVersion"] == "bm-architectural-engine/2"
    monkeypatch.setenv("BM_GENERATION_ENGINE", "legacy")
    legacy = run_generation(request())
    assert legacy["algorithmVersion"] == "captain-generation-adapter/1+d04"


# ------------------------------------------------------------------ circulation (door graph)
def test_generated_concepts_pass_the_door_graph_checks():
    from app.architecture.assessment import circulation_problems
    for concept in generate_concepts(slots=SCENARIO_A, buildable=BUILDABLE_20x30, id_factory=_ids).concepts:
        assert circulation_problems({"floors": concept.floors}) == ([], [])


def test_two_storey_upper_rooms_are_reached_through_the_stairs():
    from app.architecture.assessment import circulation_problems
    slots = [_slot("livingRoom", 4, 3), _slot("kitchen", 2.5, 2.5), _slot("staircase", 2.4, 2.4, 0),
             _slot("bedroom", 3, 3, 1, 1), _slot("bathroom", 2, 2, 1, 1), _slot("staircase", 2.4, 2.4, 1)]
    concept = generate_concepts(slots=slots, buildable=box(0, 0, 16, 20), id_factory=_ids).concepts[0]
    assert circulation_problems({"floors": concept.floors})[0] == []
    import copy
    no_stair = copy.deepcopy({"floors": concept.floors})
    for floor in no_stair["floors"]:
        for room in floor["rooms"]:
            if room["type"] == "staircase" and floor["level"] == 1:
                room["type"] = "storeRoom"  # the upper floor loses its vertical connection
    assert "CIRCULATION_ROOM_UNREACHABLE" in circulation_problems(no_stair)[0]


def test_removing_a_room_door_makes_it_unreachable_and_bathroom_pass_through_is_blocking():
    from app.architecture.assessment import circulation_problems
    import copy
    concept = generate_concepts(slots=SCENARIO_A, buildable=BUILDABLE_20x30, id_factory=_ids).concepts[0]
    floor = concept.floors[0]
    bedroom = next(r for r in floor["rooms"] if r["type"] == "bedroom")
    hallway = next(r for r in floor["rooms"] if r["type"] == "hallway")
    shared = set(bedroom["wallIds"]) & set(hallway["wallIds"])
    cut = copy.deepcopy(concept.floors)
    cut[0]["openings"] = [o for o in cut[0]["openings"] if o["wallId"] not in shared]
    assert "CIRCULATION_ROOM_UNREACHABLE" in circulation_problems({"floors": cut})[0]
    # a bathroom that is the only route to a bedroom
    bath = next(r for r in floor["rooms"] if r["type"] == "bathroom")
    via = copy.deepcopy(concept.floors)
    via[0]["openings"] = [o for o in via[0]["openings"] if o["wallId"] not in shared]
    bath_bed = set(bath["wallIds"]) & set(bedroom["wallIds"])
    if bath_bed:
        via[0]["openings"].append({"id": str(uuid4()), "type": "door", "wallId": next(iter(bath_bed)), "offset": 0.2, "width": 0.8})
        assert "BATHROOM_PASS_THROUGH" in circulation_problems({"floors": via})[0]


def test_a_narrow_hallway_is_rejected():
    from app.architecture.assessment import circulation_problems
    import copy
    concept = generate_concepts(slots=SCENARIO_A, buildable=BUILDABLE_20x30, id_factory=_ids).concepts[0]
    narrow = copy.deepcopy(concept.floors)
    hall = next(r for r in narrow[0]["rooms"] if r["type"] == "hallway")
    ys = sorted({p["y"] for p in hall["polygon"]})
    xs = sorted({p["x"] for p in hall["polygon"]})
    if ys[-1] - ys[0] < xs[-1] - xs[0]:
        for p in hall["polygon"]:
            if p["y"] == ys[-1]:
                p["y"] = ys[0] + 0.8
    else:
        for p in hall["polygon"]:
            if p["x"] == xs[-1]:
                p["x"] = xs[0] + 0.8
    assert "CORRIDOR_TOO_NARROW" in circulation_problems({"floors": narrow})[0]


# ------------------------------------------------------------------ editor normalisation
def _edit(geometry, room_id, payload, command="moveRoom"):
    from app.internal.plan_edit import EditPreviewRequest, preview
    return preview(EditPreviewRequest.model_validate({
        "schemaVersion": "captain-plan-edit-preview/1", "baseRevisionId": str(UUID(int=0xBA5E)),
        "sourceGeometry": geometry,
        "command": {"commandId": str(UUID(int=0xC0DE)), "commandType": command,
                    "floorId": geometry["floors"][0]["id"], "targetId": room_id, "payload": payload}}))


def _service_geometry():
    from types import SimpleNamespace
    from uuid import uuid5
    ids = lambda s: (lambda *p: str(uuid5(UUID(int=7), "|".join(map(str, (s, *p))))))
    concept = generate_concepts(slots=SCENARIO_A, buildable=BUILDABLE_20x30, id_factory=ids).concepts[0]
    return {"schemaVersion": "0.1-draft", "projectId": str(UUID(int=1)), "planId": str(UUID(int=2)),
            "landRevisionId": str(UUID(int=3)), "requirementsRevisionId": str(UUID(int=4)),
            "coordinateSystem": FRAME, "floors": concept.floors}


def test_accepted_edit_is_renormalised_with_canonical_walls_and_valid_access():
    from app.architecture.normalize import has_shared_walls
    geometry = _service_geometry()
    bedroom = next(r for r in geometry["floors"][0]["rooms"] if r["type"] == "bedroom")
    result = _edit(geometry, bedroom["id"], {"scaleX": 1.0, "scaleY": 1.0, "neighborPolicy": "adjustAdjacent"}, "resizeRoom")
    assert result["status"] == "accepted", result["diagnostics"]
    floor = result["candidateGeometry"]["floors"][0]
    keys = [tuple(sorted(((w["start"]["x"], w["start"]["y"]), (w["end"]["x"], w["end"]["y"])))) for w in floor["walls"]]
    assert len(keys) == len(set(keys)) and has_shared_walls(floor)
    from app.architecture.assessment import circulation_problems
    assert circulation_problems(result["candidateGeometry"])[0] == []
    assert len(floor["openings"]) == len(geometry["floors"][0]["openings"])


def test_edit_that_breaks_circulation_or_overlaps_is_rejected():
    geometry = _service_geometry()
    hallway = next(r for r in geometry["floors"][0]["rooms"] if r["type"] == "hallway")
    result = _edit(geometry, hallway["id"], {"deltaX": 0, "deltaY": 3.0, "neighborPolicy": "adjustAdjacent"})
    assert result["status"] == "rejected"
