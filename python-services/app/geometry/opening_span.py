"""The one definition of where an opening sits on its wall.

``offset`` is the distance in metres measured along the wall from ``wall.start`` towards ``wall.end`` and ``width`` continues in the same
direction. A wall may be stored end-to-start (for example after a quarter-turn of the plan), so the lower coordinate is NOT the start.
Renderers (``along`` in the drawing views, ``pointOnWall`` in the client), the editing engine and the opening validators already read it
this way; the furniture generator and validator must use this helper rather than ``min(start, end) + offset``.
"""
from __future__ import annotations


def axis_interval(start: tuple[float, float], end: tuple[float, float], offset: float, width: float) -> tuple[float, float]:
    """(low, high) of the opening along the wall's own axis (x for a horizontal wall, y for a vertical one)."""
    horizontal = abs(start[1] - end[1]) < 1e-9
    s, e = (start[0], end[0]) if horizontal else (start[1], end[1])
    direction = 1.0 if e >= s else -1.0
    a = s + direction * offset
    b = a + direction * width
    return (a, b) if a <= b else (b, a)


def opening_points(start: tuple[float, float], end: tuple[float, float], offset: float, width: float):
    """The two end points of the opening in plan, for a wall at any angle (``offset`` and ``width`` run from ``start`` towards ``end``)."""
    dx, dy = end[0] - start[0], end[1] - start[1]
    length = (dx * dx + dy * dy) ** 0.5
    if length == 0:
        raise ValueError("zero-length wall")
    ux, uy = dx / length, dy / length
    return ((start[0] + ux * offset, start[1] + uy * offset), (start[0] + ux * (offset + width), start[1] + uy * (offset + width)))
