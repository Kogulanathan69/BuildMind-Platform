"""Solar orientation criterion (design default for a tropical site, kept apart from regulation)."""
from app.architecture.quality_v3 import SOLAR_WEIGHT, WEIGHTS, solar_orientation


def _floor(window_wall_start, window_wall_end):
    # one 5x4 m bedroom, walls: south(0), east(1), north(2), west(3); one window on the chosen wall
    pts = [(0, 0), (5, 0), (5, 4), (0, 4)]
    walls = []
    for i in range(4):
        a, b = pts[i], pts[(i + 1) % 4]
        walls.append({"id": f"w{i}", "start": {"x": a[0], "y": a[1]}, "end": {"x": b[0], "y": b[1]}, "thickness": 0.23})
    room = {"id": "r1", "type": "bedroom", "polygon": [{"x": x, "y": y} for x, y in pts], "wallIds": [w["id"] for w in walls]}
    return walls, room


def _plan(window_wall: str):
    walls, room = _floor(0, 0)
    return [{"level": 0, "rooms": [room], "walls": walls,
             "openings": [{"type": "window", "wallId": window_wall, "width": 1.2}]}]


def test_north_up_window_on_south_wall_scores_full():
    score, note = solar_orientation(_plan("w0"), 0.0)  # wall w0 faces -Y = south when north is +Y
    assert score == 1.0 and "south" in note.lower()


def test_west_only_window_scores_low():
    score, _ = solar_orientation(_plan("w3"), 0.0)  # w3 faces -X = west
    assert score == 0.2


def test_east_only_window_is_middling():
    score, _ = solar_orientation(_plan("w1"), 0.0)
    assert score == 0.6


def test_rotating_north_changes_the_result():
    # north bearing 90: north points along +X, so the +X wall (w1) faces north and the -X wall (w3) faces south
    assert solar_orientation(_plan("w1"), 90.0)[0] == 1.0
    assert solar_orientation(_plan("w0"), 90.0)[0] == 0.6  # -Y wall faces east (clockwise from +X north)
    assert solar_orientation(_plan("w2"), 90.0)[0] == 0.2  # +Y wall faces west


def test_no_windowed_habitable_rooms_is_neutral():
    plan = _plan("w0")
    plan[0]["openings"] = []
    assert solar_orientation(plan, 0.0)[0] == 1.0


def test_weight_is_declared():
    assert 0 < SOLAR_WEIGHT < 0.1 and abs(sum(WEIGHTS.values()) - 1.0) < 1e-9
