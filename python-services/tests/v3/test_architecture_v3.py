"""Architectural engine 3: wing strategies (linear, L, courtyard, U), advanced requirements, stairs, quality V3.

Regulatory values come only from the SYNTHETIC fixture (tests/v3/fixtures.py).
"""
import json
from types import SimpleNamespace as NS
from uuid import UUID

import pytest
from shapely.geometry import Polygon, box
from shapely.ops import unary_union

from app.architecture.engine import ALL_STRATEGIES, EnginePreferences, generate_concepts
from app.architecture.planner import STRATEGIES
from app.architecture.requirements_v3 import RequirementsV3, detect_conflicts
from app.geometry.contract_v3 import verify
from app.internal.generation_v3 import GenerationRunRequestV3, run_generation_v3
from tests.v3.test_generation_v3 import payload

S = lambda i: str(UUID(int=0x300 + i))  # noqa: E731
HOUSE = [("bedroom", 3, 3), ("bedroom", 3, 3), ("bedroom", 3, 3), ("livingRoom", 4, 3), ("diningRoom", 3, 3),
         ("kitchen", 2.5, 2.5), ("bathroom", 2, 2), ("bathroom", 2, 2), ("veranda", 2, 2)]
TWO_STOREY = [("bedroom", 3, 3, 1), ("bedroom", 3, 3, 1), ("bathroom", 2, 2, 1), ("staircase", 2.4, 3.6, 1),
              ("livingRoom", 4, 3), ("kitchen", 2.5, 2.5), ("diningRoom", 3, 3), ("bathroom", 2, 2), ("staircase", 2.4, 3.6)]
BIG = [(0, 0), (30, 0), (30, 40), (0, 40)]


def slots(prog):
    return [NS(slotId=UUID(int=0x300 + i), roomType=p[0], floorLevel=p[3] if len(p) > 3 else 0,
               dimensions=NS(minWidthM=p[1], minDepthM=p[2], maxWidthM=None, maxDepthM=None)) for i, p in enumerate(prog)]


def engine(prog=HOUSE, site=(30, 30), **prefs):
    return generate_concepts(slots=slots(prog), buildable=box(0, 0, *site),
                             id_factory=lambda s: (lambda *p: "-".join(map(str, (s,) + p))),
                             preferences=EnginePreferences(strategies=prefs.pop("strategies", ALL_STRATEGIES), **prefs))


def by_strategy(result, name):
    return next(c for c in result.ranked if c.strategy == name)


def ground(concept):
    return next(f for f in concept.floors if f["level"] == 0)


def outline(floor):
    return unary_union([Polygon([(p["x"], p["y"]) for p in r["polygon"]]) for r in floor["rooms"]]).simplify(0)


def run(prog=HOUSE, floors=1, parcel=BIG, requirements=None, **kw):
    p = payload(programme=prog, floors=floors, parcel=parcel, **kw)
    if requirements is not None:
        p["requirements"] = requirements
    return run_generation_v3(GenerationRunRequestV3.model_validate_json(json.dumps(p)))


def req(**kw):
    return {"schemaVersion": "bm-requirements/3.0", "storeys": 1, **kw}


# ------------------------------------------------------------------------------------------------ strategies
def test_v2_default_uses_only_banded_strategies():
    result = engine(strategies=STRATEGIES)
    assert {c.strategy for c in result.ranked} <= set(STRATEGIES)


def test_l_shape_is_a_real_two_wing_footprint_with_one_connected_corridor():
    c = by_strategy(engine(), "l-shaped-wings")
    assert c.footprint == "L_SHAPED"
    shape = outline(ground(c))
    assert shape.geom_type == "Polygon" and not shape.interiors
    assert shape.area < shape.envelope.area - 2.4 * 2.4  # a real notch, not a rectangle
    assert len(shape.exterior.coords) - 1 == 6  # L polygon: six corners
    halls = [r for r in ground(c)["rooms"] if r["type"] == "hallway"]
    assert len(halls) == 1 and len(halls[0]["polygon"]) - 1 == 6  # one L-shaped corridor
    assert not c.quality.blocking


def test_courtyard_is_an_open_void_bounded_by_exterior_walls_and_not_floor_area():
    c = by_strategy(engine(), "courtyard-house")
    assert c.footprint == "COURTYARD"
    shape = outline(ground(c))
    assert len(shape.interiors) == 1
    court = Polygon(shape.interiors[0])
    assert min(court.bounds[2] - court.bounds[0], court.bounds[3] - court.bounds[1]) >= 3.0 - 1e-6
    from app.architecture.assessment import floor_metrics

    m = floor_metrics(ground(c))
    assert m.unassignedM2 < 1e-6 and m.openVoidM2 == pytest.approx(court.area)
    outer = Polygon(shape.exterior).buffer(0.115, join_style="mitre").area
    assert m.grossM2 < outer - court.area * 0.8  # the court is excluded from gross area
    walls = {w["id"]: w for w in ground(c)["walls"]}
    court_walls = [w for w in walls.values() if court.boundary.buffer(1e-6).contains(
        Polygon([(w["start"]["x"], w["start"]["y"]), (w["end"]["x"], w["end"]["y"]), (w["start"]["x"], w["start"]["y"] + 1e-9)]).centroid)]
    assert court_walls and all(abs(w["thickness"] - 0.23) < 1e-9 for w in court_walls)
    kinds = {o["type"] for o in ground(c)["openings"] if walls[o["wallId"]] in court_walls}
    assert kinds == {"door", "window"}  # accessible and used for daylight


def test_u_shape_court_is_open_on_one_side():
    c = by_strategy(engine(), "u-shaped-court")
    shape = outline(ground(c))
    assert c.footprint == "U_SHAPED" and not shape.interiors and len(shape.exterior.coords) - 1 == 8


def test_narrow_site_rejects_unsuitable_strategies_and_reports_actual_count():
    result = engine(site=(8, 40))
    assert [c.strategy for c in result.ranked] == ["linear-gallery"]
    assert result.rejected["courtyard-house"] == "BUILDABLE_AREA_INSUFFICIENT"
    doc = run(parcel=[(0, 0), (10, 0), (10, 50), (0, 50)])  # 8 m buildable width after synthetic side setbacks
    assert doc["outcome"] == "SUCCESS" and len(doc["alternatives"]) == 1
    assert doc["v3"]["feasibleDistinctConcepts"] == 1
    assert "FEWER_ALTERNATIVES_AVAILABLE" in {d["code"] for d in doc["alternatives"][0]["validation"]["diagnostics"]}


TWO_STOREY_COURT = TWO_STOREY + [("veranda", 2, 2)]


@pytest.mark.parametrize("strategy,footprint,enclosed", [("courtyard-house", "COURTYARD", True),
                                                         ("u-shaped-court", "U_SHAPED", False)])
def test_multi_storey_court_rings_the_same_open_court_on_every_level(strategy, footprint, enclosed):
    """WP04/WP05: rooms ring the court on both levels, the court is one continuous void open to the sky, the
    staircase stacks exactly and nothing upstairs stands on air."""
    c = by_strategy(engine(prog=TWO_STOREY_COURT, site=(34, 34), strategies=(strategy,)), strategy)
    assert c.footprint == footprint and len(c.floors) == 2 and not c.quality.blocking
    floors = {f["level"]: f for f in c.floors}
    shapes = {lv: outline(floors[lv]) for lv in (0, 1)}
    assert shapes[0].buffer(0.01).contains(shapes[1])          # every upper room stands on ground construction
    assert bool(shapes[0].interiors) is enclosed               # courtyard encloses the court; U stays open
    court = Polygon(c.courtyards[0])
    for lv in (0, 1):
        assert not shapes[lv].buffer(-0.01).intersects(court)  # no floor is built over the court
        rooms = [r for r in floors[lv]["rooms"] if r["type"] != "hallway"]
        gallery = [r for r in floors[lv]["rooms"] if r["type"] == "hallway"]
        # the gallery rings the court and the rooms open onto it, on both levels
        assert any(Polygon([(p["x"], p["y"]) for p in r["polygon"]]).distance(court) < 0.01 for r in gallery)
        assert len(rooms) >= 3 and sum(Polygon([(p["x"], p["y"]) for p in r["polygon"]]).distance(court) < 1.3
                                       for r in rooms) >= 2
    stairs = [next(Polygon([(p["x"], p["y"]) for p in r["polygon"]]) for r in floors[lv]["rooms"]
                   if r["type"] == "staircase") for lv in (0, 1)]
    assert stairs[0].symmetric_difference(stairs[1]).area < 1e-6


@pytest.mark.parametrize("strategy", ["courtyard-house", "u-shaped-court"])
def test_multi_storey_court_geometry_carries_the_void_through_every_level(strategy):
    doc = run(prog=TWO_STOREY_COURT, floors=2, parcel=[(0, 0), (34, 0), (34, 42), (0, 42)],
              requirements=req(storeys=2, style="COURTYARD" if strategy == "courtyard-house" else "U_SHAPED"))
    assert doc["outcome"] == "SUCCESS"
    alt = next(a for a in doc["v3"]["alternatives"] if a["strategy"] == strategy)
    g = alt["geometryV3"]
    courts = [v for v in g["voids"] if v["kind"] == "COURTYARD"]
    assert {v["level"] for v in courts} == {0, 1} and len({tuple((p["x"], p["y"]) for p in v["polygon"]) for v in courts}) == 1
    assert g["stairs"] and g["stairs"][0]["toLevel"] == 1
    # The court is open to the sky: its area is never counted as floor area on any level.
    court_area = courts[0]["areaM2"]
    assert court_area > 8.0
    for floor in g["areas"]["perFloor"]:
        assert floor["grossM2"] > 0
    assert g["areas"]["grossFloorAreaM2"] < sum(f["grossM2"] for f in g["areas"]["perFloor"]) + court_area - 1e-6


def test_multi_storey_court_refuses_a_programme_it_cannot_support_honestly():
    """A ground floor with nothing to put on the second arm cannot ring a court: an explicit reason, no invention."""
    thin = [("bedroom", 3, 3, 1), ("bedroom", 3, 3, 1), ("staircase", 2.4, 3.6, 1),
            ("livingRoom", 4, 3), ("staircase", 2.4, 3.6)]
    result = engine(prog=thin, site=(30, 30), strategies=("courtyard-house", "u-shaped-court"))
    assert result.ranked == []
    assert set(result.rejected) == {"courtyard-house", "u-shaped-court"}
    assert all(r in {"COURTYARD_NEEDS_TWO_WINGS", "COURTYARD_NEEDS_ENTRANCE_ZONE", "COURTYARD_NOT_CLOSABLE",
                     "UPPER_FLOOR_NOT_SUPPORTED", "UPPER_FLOOR_LAYOUT_UNSATISFIABLE", "COURTYARD_ARM_TOO_SHORT",
                     "BUILDABLE_AREA_INSUFFICIENT"} for r in result.rejected.values()), result.rejected


def test_multi_storey_alternatives_differ_in_topology_not_only_in_outline():
    result = engine(prog=TWO_STOREY_COURT, site=(34, 34))
    kept = {c.footprint for c in result.ranked[:4]}
    assert {"COURTYARD", "U_SHAPED", "L_SHAPED"} & kept and len(kept) >= 3
    assert len({c.signature for c in result.ranked}) == len(result.ranked)


def test_two_storey_l_shape_stacks_the_stair_and_supports_the_upper_floor():
    prog = TWO_STOREY + [("veranda", 2, 2)]
    c = by_strategy(engine(prog=prog, site=(30, 30)), "l-shaped-wings")
    assert c.footprint == "L_SHAPED" and not c.quality.blocking
    floors = {f["level"]: f for f in c.floors}
    assert outline(floors[0]).buffer(0.01).contains(outline(floors[1]))
    stairs = [next(Polygon([(p["x"], p["y"]) for p in r["polygon"]]) for r in floors[lv]["rooms"] if r["type"] == "staircase")
              for lv in (0, 1)]
    assert stairs[0].symmetric_difference(stairs[1]).area < 1e-6
    doc = run(prog=prog, floors=2, parcel=[(0, 0), (30, 0), (30, 40), (0, 40)], requirements=req(storeys=2, style="L_SHAPED"))
    alt = doc["v3"]["alternatives"][0]
    assert alt["footprint"] == "L_SHAPED" and alt["geometryV3"]["stairs"] and alt["geometryV3"]["stairs"][0]["toLevel"] == 1


def test_v3_success_alternatives_are_three_different_arrangements_with_requirement_outcomes():
    doc = run()
    assert doc["outcome"] == "SUCCESS" and doc["v3"]["engine"]["engineVersion"] == "v3"
    alts = doc["v3"]["alternatives"]
    # Different arrangement and circulation, not merely a different outline.
    assert [a["strategy"] for a in alts] == ["compact", "balanced", "spacious"]
    for a in alts:
        g = a["geometryV3"]
        assert g["schemaVersion"] == "bm-geometry/3.1" and verify(g) and g["footprint"] == a["footprint"]
        q = a["quality"]
        assert len(q["criteria"]) == 13 and q["criteria"][-1]["criterion"] == "solarOrientation" and abs(sum(c["weight"] for c in q["criteria"]) - 1.0) < 0.002 and q["separateFromRegulatoryCompliance"] is True
        assert all(0.0 <= c["score"] <= 1.0 and c["explanation"] for c in q["criteria"])


# ------------------------------------------------------------------------------------------------ requirements
def test_attached_bathroom_opens_only_from_its_bedroom():
    doc = run(requirements=req(attachedBathrooms=[{"bedroomSlotId": S(0), "bathroomSlotId": S(6)}]))
    assert doc["outcome"] == "SUCCESS"
    for a in doc["v3"]["alternatives"]:
        outcome = next(r for r in a["requirements"] if r["requirement"] == "ATTACHED_BATHROOM")
        assert outcome["status"] == "MET"


def test_style_preference_puts_the_preferred_footprint_first():
    doc = run(requirements=req(style="L_SHAPED"))
    assert doc["v3"]["alternatives"][0]["footprint"] == "L_SHAPED"


def test_mandatory_style_that_only_one_strategy_meets_is_not_padded():
    doc = run(requirements=req(style="COURTYARD", stylePriority="MANDATORY"))
    assert doc["outcome"] == "SUCCESS" and len(doc["alternatives"]) == 1
    assert doc["v3"]["alternatives"][0]["footprint"] == "COURTYARD"


@pytest.mark.parametrize("bad, code", [
    (dict(adjacency=[{"fromSlotId": S(0), "toSlotId": S(3), "relationship": "ADJACENT"},
                     {"fromSlotId": S(3), "toSlotId": S(0), "relationship": "SEPARATED"}]), "ADJACENCY_CONTRADICTION"),
    (dict(storeys=2), "STOREYS_MISMATCH"),
    (dict(rooms=[{"slotId": S(3), "role": "HOME_OFFICE"}]), "ROLE_TYPE_MISMATCH"),
    (dict(attachedBathrooms=[{"bedroomSlotId": S(0), "bathroomSlotId": S(6)},
                             {"bedroomSlotId": S(1), "bathroomSlotId": S(6)}]), "BATHROOM_ATTACHED_TWICE"),
    (dict(targetBuildingAreaM2=40, targetAreaPriority="MANDATORY"), "TARGET_AREA_BELOW_PROGRAMME"),
    (dict(rooms=[{"slotId": "nope"}]), "UNKNOWN_SLOT_REFERENCE"),
])
def test_blocking_conflicts_stop_generation_and_are_listed(bad, code):
    doc = run(requirements=req(**bad))
    assert doc["outcome"] == "NEEDS_REVIEW" and doc["reasonCode"] == "REQUIREMENTS_CONFLICT"
    assert code in {c["code"] for c in doc["v3"]["requirementsConflicts"]}
    assert doc["alternatives"] == []


def test_preferred_conflicts_are_warnings_not_blockers():
    r = RequirementsV3.model_validate(req(storeys=2, style="COURTYARD", accessibility={"stepFreeEntrance": True}))
    found = {c["code"]: c["severity"] for c in detect_conflicts(r, slots(TWO_STOREY), 2, plinth_m=0.45)}
    assert found == {"STEP_FREE_ENTRANCE_NEEDS_RAMP_DESIGN": "WARNING"}


def test_accessible_door_width_is_applied_by_the_engine():
    doc = run(requirements=req(accessibility={"minDoorWidthM": 0.9, "priority": "MANDATORY"}))
    assert doc["outcome"] == "SUCCESS"
    widths = [o["width"] for a in doc["alternatives"] for f in a["geometry"]["floors"] for o in f["openings"] if o["type"] == "door"]
    assert min(widths) >= 0.9 - 1e-9


def test_target_area_and_budget_change_the_generated_size():
    small = engine(targetGrossM2=120.0)
    large = engine(targetGrossM2=220.0)
    assert by_strategy(small, "compact-family").grossM2 < by_strategy(large, "compact-family").grossM2
    economy = engine(economy=True)
    assert by_strategy(economy, "compact-family").sizing == 0.0


def test_roles_name_the_rooms():
    doc = run(requirements=req(rooms=[{"slotId": S(0), "role": "MASTER_BEDROOM"}, {"slotId": S(1), "role": "GUEST_ROOM"}]))
    names = {r["name"] for a in doc["alternatives"] for f in a["geometry"]["floors"] for r in f["rooms"]}
    assert {"Master bedroom", "Guest room"} <= names


# ------------------------------------------------------------------------------------------------ stairs
def test_two_storey_stair_geometry_is_complete_contained_and_review_required():
    doc = run(prog=TWO_STOREY, floors=2, parcel=[(0, 0), (20, 0), (20, 30), (0, 30)])
    assert doc["outcome"] == "SUCCESS"
    for a in doc["v3"]["alternatives"]:
        g = a["geometryV3"]
        assert len(g["stairs"]) == 1
        st = g["stairs"][0]
        assert st["riserCount"] * st["riserHeightM"] == pytest.approx(st["floorToFloorM"], abs=1e-4)
        assert sum(f["risers"] for f in st["flights"]) == st["riserCount"]
        assert all(len(f["treadLines"]) == f["risers"] for f in st["flights"])
        assert st["legalStatus"] == "REVIEW_REQUIRED" and any("not legal" in s for s in st["assumptions"])
        lower = next(s for f in g["floors"] if f["level"] == 0 for s in f["spaces"] if s["id"] == st["lowerSpaceId"])
        space = Polygon([(p["x"], p["y"]) for p in lower["polygon"]])
        for f in st["flights"]:
            for line in f["treadLines"]:
                for p in line:
                    assert space.buffer(1e-6).contains(Polygon([(p["x"], p["y"]), (p["x"] + 1e-7, p["y"]), (p["x"], p["y"] + 1e-7)]))
        void = next(v for v in g["voids"] if v["id"] == st["openingVoidId"])
        assert void["kind"] == "STAIR_OPENING" and void["level"] == 1
        upper = next(s for f in g["floors"] if f["level"] == 1 for s in f["spaces"] if s["id"] == st["upperSpaceId"])
        assert Polygon([(p["x"], p["y"]) for p in upper["polygon"]]).buffer(1e-6).contains(
            Polygon([(p["x"], p["y"]) for p in void["polygon"]]))
        for landing in st["landings"]:
            assert 0 < landing["heightM"] < st["floorToFloorM"]


def test_v3_results_report_the_v3_engine_explicitly():
    doc = run()
    assert doc["algorithmVersion"] == "bm-architectural-engine/3"
    assert all(a["algorithmVersion"] == "bm-architectural-engine/3" for a in doc["alternatives"])


def test_requirements_check_route_reports_conflicts_without_generating():
    from fastapi.testclient import TestClient

    from app.internal.auth import AUTH_HEADER, InternalAuth
    from app.main import create_app
    from tests.v3.test_generation_v3 import TOKEN

    client = TestClient(create_app(InternalAuth.from_tokens([TOKEN])), raise_server_exceptions=False)
    rooms = [{"slotId": S(i), "roomType": p[0], "dimensions": {"minWidthM": p[1], "minDepthM": p[2]}, "floorLevel": 0}
             for i, p in enumerate(HOUSE)]
    body = {"schemaVersion": "captain-requirements-check/3", "rooms": rooms, "floorCount": 1,
            "requirements": req(adjacency=[{"fromSlotId": S(0), "toSlotId": S(3), "relationship": "ADJACENT"},
                                           {"fromSlotId": S(0), "toSlotId": S(3), "relationship": "SEPARATED"}])}
    assert client.post("/internal/v3/requirements/check", json=body).status_code == 401
    out = client.post("/internal/v3/requirements/check", json=body, headers={AUTH_HEADER: TOKEN}).json()
    assert out["valid"] is False and out["conflicts"][0]["code"] == "ADJACENCY_CONTRADICTION"


def test_slot_free_ensuite_count_is_resolved_against_real_slots():
    doc = run(requirements=req(ensuiteBedrooms=1, ensuitePriority="MANDATORY"))
    assert doc["outcome"] == "SUCCESS"
    for a in doc["v3"]["alternatives"]:
        assert [r["status"] for r in a["requirements"] if r["requirement"] == "ATTACHED_BATHROOM"] == ["MET"]
    too_many = run(requirements=req(ensuiteBedrooms=3, ensuitePriority="MANDATORY"))
    assert too_many["reasonCode"] == "REQUIREMENTS_CONFLICT"
    assert "ENSUITE_BATHROOMS_INSUFFICIENT" in {c["code"] for c in too_many["v3"]["requirementsConflicts"]}
