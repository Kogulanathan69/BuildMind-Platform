"""opening_span: forward, reversed, horizontal, vertical and rotated walls."""
import math

import pytest

from app.geometry.opening_span import axis_interval, opening_points


@pytest.mark.parametrize("start,end,expected", [
    ((0, 0), (5, 0), (0.5, 1.4)),     # horizontal forward
    ((5, 0), (0, 0), (3.6, 4.5)),     # horizontal reversed
    ((0, 0), (0, 4), (0.5, 1.4)),     # vertical forward
    ((0, 4), (0, 0), (2.6, 3.5)),     # vertical reversed
])
def test_axis_interval(start, end, expected):
    lo, hi = axis_interval(start, end, 0.5, 0.9)
    assert (round(lo, 6), round(hi, 6)) == expected


@pytest.mark.parametrize("angle", [0, 30, 90, 137, 180, 270, 315])
def test_opening_points_rotated_and_reversed(angle):
    a = math.radians(angle)
    start = (3.0, 2.0)
    end = (3.0 + 5 * math.cos(a), 2.0 + 5 * math.sin(a))
    for s, e in ((start, end), (end, start)):  # either storage direction
        p, q = opening_points(s, e, 0.5, 0.9)
        assert math.dist(p, s) == pytest.approx(0.5) and math.dist(q, s) == pytest.approx(1.4)
        assert math.dist(p, q) == pytest.approx(0.9)
        # lies on the wall line
        cross = (e[0] - s[0]) * (q[1] - s[1]) - (e[1] - s[1]) * (q[0] - s[0])
        assert abs(cross) < 1e-9
