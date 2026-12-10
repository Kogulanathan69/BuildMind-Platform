"""Re-canonicalising a floor after a manual edit must keep an opening where it is even when its wall is stored end-to-start."""
import pytest

from app.architecture.normalize import normalize_floor

P = lambda x, y: {"x": x, "y": y}  # noqa: E731


def _floor(south_start, south_end, offset):
    return {
        "id": "f0", "level": 0,
        "rooms": [{"id": "r1", "type": "livingRoom", "wallIds": ["ws", "we", "wn", "ww"],
                   "polygon": [P(0, 0), P(4, 0), P(4, 3), P(0, 3), P(0, 0)]}],
        "walls": [{"id": "ws", "start": P(*south_start), "end": P(*south_end), "thickness": 0.23},
                  {"id": "we", "start": P(4, 0), "end": P(4, 3), "thickness": 0.23},
                  {"id": "wn", "start": P(0, 3), "end": P(4, 3), "thickness": 0.23},
                  {"id": "ww", "start": P(0, 0), "end": P(0, 3), "thickness": 0.23}],
        "openings": [{"id": "o1", "type": "window", "wallId": "ws", "offset": offset, "width": 0.9}],
    }


def _world_span(floor):
    o = floor["openings"][0]
    w = next(w for w in floor["walls"] if w["id"] == o["wallId"])
    (sx, sy), (ex, ey) = (w["start"]["x"], w["start"]["y"]), (w["end"]["x"], w["end"]["y"])
    d = 1.0 if ex >= sx else -1.0
    a = sx + d * o["offset"]
    return round(min(a, a + d * o["width"]), 4), round(max(a, a + d * o["width"]), 4), round(sy, 4), round(ey, 4)


@pytest.mark.parametrize("start,end,offset,expected", [
    ((0, 0), (4, 0), 0.5, (0.5, 1.4)),      # forward wall: opening 0.5 m from the west end
    ((4, 0), (0, 0), 0.5, (2.6, 3.5)),      # reversed wall: 0.5 m from the east end, which is where the window is drawn
])
def test_opening_keeps_its_world_position_through_normalisation(start, end, offset, expected):
    out, problems = normalize_floor(_floor(start, end, offset))
    assert problems == [], problems
    lo, hi, y0, y1 = _world_span(out)
    assert (lo, hi) == expected and y0 == y1 == 0.0
