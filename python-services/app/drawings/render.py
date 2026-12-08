"""Paper-space iteration shared by the SVG and PDF writers (one transform, so both formats agree exactly)."""
from __future__ import annotations

from math import cos, radians, sin

from app.drawings.model import LAYERS, Arc, Circle, Line, Poly, Sheet, Text


def weight(item) -> float:
    w = getattr(item, "weight", None)
    return LAYERS.get(item.layer, (0.18, 7))[0] if w is None else w


def paper_items(sheet: Sheet):
    """Yield (kind, data, item) in paper millimetres (origin bottom-left, y up)."""
    for placed in sheet.views:
        v = placed.view
        k = 1.0 if v.paper else 1000.0 / v.scale
        ox, oy = placed.origin

        def P(p, ox=ox, oy=oy, k=k, placed=placed):
            return placed.x_mm + (p[0] - ox) * k, placed.y_mm + (p[1] - oy) * k

        for it in v.items:
            yield from _one(it, P, k)
    for it in sheet.items:
        yield from _one(it, lambda p: p, 1.0)


def _one(it, P, k):
    if isinstance(it, Line):
        yield "line", (P(it.a), P(it.b)), it
    elif isinstance(it, Poly):
        yield "poly", tuple(P(p) for p in it.pts), it
    elif isinstance(it, Arc):
        yield "arc", (P(it.centre), it.radius * k, it.start_deg, it.end_deg), it
    elif isinstance(it, Circle):
        yield "circle", (P(it.centre), it.radius_mm), it
    elif isinstance(it, Text):
        yield "text", P(it.pos), it


def arc_points(c, r, a0, a1, step_deg: float = 6.0):
    sweep = (a1 - a0) % 360 or 360
    n = max(2, int(sweep / step_deg) + 1)
    return [(c[0] + r * cos(radians(a0 + sweep * i / (n - 1))), c[1] + r * sin(radians(a0 + sweep * i / (n - 1)))) for i in range(n)]
