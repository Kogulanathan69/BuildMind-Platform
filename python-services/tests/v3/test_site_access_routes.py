"""The pedestrian path reaches the road without crossing the house, whichever way the entrance faces."""

import pytest
from shapely.geometry import LineString, Polygon

from app.architecture.site_layout import plan_site_access
from app.geometry.planning_frame import turn_ring

LAND = [(0.0, 0.0), (20.0, 0.0), (20.0, 24.0), (0.0, 24.0)]
HOUSE = [(6.0, 8.0), (14.0, 8.0), (14.0, 16.0), (6.0, 16.0)]
ENTRANCES = {"front": (10.0, 7.95), "side": (14.05, 12.0), "rear": (10.0, 16.05)}
ROADS = {"one": ("FRONT", "SIDE", "REAR", "SIDE"), "corner": ("FRONT", "FRONT", "REAR", "SIDE"),
         "three": ("FRONT", "FRONT", "SIDE", "FRONT")}


@pytest.mark.parametrize("facing", ENTRANCES)
@pytest.mark.parametrize("roads", ROADS)
@pytest.mark.parametrize("angle", [0.0, 23.0])
def test_path_joins_the_entrance_to_a_road_side_around_the_house(facing, roads, angle):
    land = turn_ring(LAND, angle) if angle else LAND
    house = Polygon(turn_ring(HOUSE, angle) if angle else HOUSE)
    entrance = turn_ring([ENTRANCES[facing]], angle)[0] if angle else ENTRANCES[facing]

    layout = plan_site_access(land, ROADS[roads], house, entrance, 0)

    assert layout.path, layout.diagnostics
    path = Polygon(layout.path)
    assert Polygon(land).buffer(1e-3).covers(path)
    assert path.intersection(house).area < 1e-3
    fronts = [LineString([land[i], land[(i + 1) % 4]]) for i, r in enumerate(ROADS[roads]) if r == "FRONT"]
    assert any(path.buffer(1e-3).intersects(f) for f in fronts)


@pytest.mark.parametrize("angle", [0.0, 23.0])
def test_a_surveyed_gate_on_a_road_side_is_reached_in_preference_to_other_road_sides(angle):
    land = turn_ring(LAND, angle) if angle else LAND
    house = Polygon(turn_ring(HOUSE, angle) if angle else HOUSE)
    entrance = turn_ring([ENTRANCES["front"]], angle)[0] if angle else ENTRANCES["front"]
    roles = ROADS["corner"]  # sides 0 and 1 are road sides; side 0 is the shorter walk from the front door

    plain = plan_site_access(land, roles, house, entrance, 0)
    gated = plan_site_access(land, roles, house, entrance, 0, gate_edges=(1,))

    side = LineString([land[1], land[2]])
    assert gated.path and Polygon(gated.path).buffer(1e-3).intersects(side)
    assert "SITE_ACCESS_SURVEY_GATE_USED" in gated.diagnostics
    assert "SITE_ACCESS_SURVEY_GATE_USED" not in plain.diagnostics
    assert Polygon(gated.path).intersection(house).area < 1e-3
    assert Polygon(land).buffer(1e-3).covers(Polygon(gated.path))


def test_a_gate_on_a_side_that_is_not_a_confirmed_road_side_changes_nothing_and_is_reported():
    house = Polygon(HOUSE)
    plain = plan_site_access(LAND, ROADS["one"], house, ENTRANCES["front"], 0)
    gated = plan_site_access(LAND, ROADS["one"], house, ENTRANCES["front"], 0, gate_edges=(2,))
    assert gated.path == plain.path
    assert "SITE_GATE_NOT_ON_CONFIRMED_FRONTAGE" in gated.diagnostics
    assert "SITE_ACCESS_SURVEY_GATE_USED" not in gated.diagnostics
