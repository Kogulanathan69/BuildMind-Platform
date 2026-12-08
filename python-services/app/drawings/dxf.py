"""DXF writer (R12 ASCII) from the unified drawing views (Work Package 08).

Model space is in MILLIMETRES at true size (1 drawing unit = 1 mm). Each view is placed at its own offset so the
views never overlap; ``layout_offsets`` records where. Annotation sizes follow the view scale (a 2.5 mm text at
1:100 is 250 mm high). Schedules and notes are placed as if at 1:100. Written without a DXF library so the
independent validation (ezdxf in the tests) really is independent of the writer.
"""
from __future__ import annotations

from app.drawings.model import DASHES, LAYERS, Arc, Circle, Line, Poly, Text, View
from app.drawings.render import arc_points

LTYPES = {"dashed": "DASHED", "hidden": "HIDDEN", "center": "CENTER", "border": "BORDER"}
TABLE_SCALE = 100
GAP_MM = 8000.0


def _enc(text: str) -> str:
    return "".join(c if 32 <= ord(c) < 127 else f"\\U+{ord(c):04X}" for c in text)


class _W:
    def __init__(self):
        self.out: list[str] = []

    def g(self, code: int, value) -> None:
        if isinstance(value, float):
            value = f"{value:.4f}"
        self.out.append(f"{code:>3}\n{value}")


def layout_offsets(views: list[View]) -> dict[str, tuple[float, float, float]]:
    """{view key: (dx mm, dy mm, factor)} — model mm = (x - minx) * factor + dx."""
    offsets = {}
    x = 0.0
    y_row = 0.0
    row_h = 0.0
    for v in views:
        x0, y0, x1, y1 = v.bounds()
        factor = TABLE_SCALE if v.paper else 1000.0
        w, h = (x1 - x0) * factor, (y1 - y0) * factor
        if x > 0 and x + w > 120000:
            x, y_row, row_h = 0.0, y_row - row_h - GAP_MM * 2, 0.0
        offsets[v.key] = (x - x0 * factor, y_row - y1 * factor, factor)
        x += w + GAP_MM
        row_h = max(row_h, h)
    return offsets


def views_dxf(views: list[View], meta: dict) -> str:
    from shapely import constrained_delaunay_triangles
    from shapely.geometry import Polygon

    w = _W()
    for k, v in sorted(meta.items()):
        w.g(999, f"{k}={v}")
    w.g(999, "units=millimetres model space, true size")
    w.g(0, "SECTION"); w.g(2, "HEADER")
    w.g(9, "$ACADVER"); w.g(1, "AC1009")
    w.g(9, "$MEASUREMENT"); w.g(70, 1)
    w.g(9, "$LTSCALE"); w.g(40, 100.0)
    w.g(9, "$DWGCODEPAGE"); w.g(3, "ANSI_1252")
    w.g(0, "ENDSEC")
    w.g(0, "SECTION"); w.g(2, "TABLES")
    w.g(0, "TABLE"); w.g(2, "LTYPE"); w.g(70, len(LTYPES) + 1)
    w.g(0, "LTYPE"); w.g(2, "CONTINUOUS"); w.g(70, 0); w.g(3, "Solid line"); w.g(72, 65); w.g(73, 0); w.g(40, 0.0)
    for key, name in LTYPES.items():
        pat = DASHES[key]
        w.g(0, "LTYPE"); w.g(2, name); w.g(70, 0); w.g(3, name.title()); w.g(72, 65); w.g(73, len(pat)); w.g(40, float(sum(pat)))
        for i, d in enumerate(pat):
            w.g(49, float(d if i % 2 == 0 else -d))
    w.g(0, "ENDTAB")
    w.g(0, "TABLE"); w.g(2, "LAYER"); w.g(70, len(LAYERS) + 1)
    w.g(0, "LAYER"); w.g(2, "0"); w.g(70, 0); w.g(62, 7); w.g(6, "CONTINUOUS")
    for name, (_wt, color) in LAYERS.items():
        w.g(0, "LAYER"); w.g(2, name); w.g(70, 0); w.g(62, color); w.g(6, "CONTINUOUS")
    w.g(0, "ENDTAB")
    w.g(0, "TABLE"); w.g(2, "STYLE"); w.g(70, 1)
    w.g(0, "STYLE"); w.g(2, "STANDARD"); w.g(70, 0); w.g(40, 0.0); w.g(41, 1.0); w.g(50, 0.0); w.g(71, 0); w.g(42, 2.5); w.g(3, "txt"); w.g(4, "")
    w.g(0, "ENDTAB")
    w.g(0, "ENDSEC")
    w.g(0, "SECTION"); w.g(2, "ENTITIES")
    offsets = layout_offsets(views)

    def common(layer, dash=None):
        w.g(8, layer)
        if dash:
            w.g(6, LTYPES[dash])

    for v in views:
        dx, dy, f = offsets[v.key]
        m = 1.0 if v.paper else v.scale / 1000.0  # model metres per paper mm (paper views: mm)
        tscale = TABLE_SCALE if v.paper else v.scale  # model mm per paper mm

        def P(p, dx=dx, dy=dy, f=f):
            return p[0] * f + dx, p[1] * f + dy

        x0, y0, x1, y1 = v.bounds()
        tx, ty = P((x0, y1))
        _text(w, (tx, ty + 6 * tscale), f"{v.title}" + ("" if v.paper else f"  1:{v.scale}"), 3.5 * tscale, "A-ANNO-TEXT", 0, 0)
        for it in v.items:
            if isinstance(it, Line):
                (ax, ay), (bx, by) = P(it.a), P(it.b)
                w.g(0, "LINE"); common(it.layer, it.dash)
                w.g(10, ax); w.g(20, ay); w.g(30, 0.0); w.g(11, bx); w.g(21, by); w.g(31, 0.0)
            elif isinstance(it, Poly):
                pts = [P(p) for p in it.pts]
                if it.fill in ("poche", "poche-light") and len(pts) >= 3:
                    poly = Polygon(pts).buffer(0)
                    if not poly.is_empty:
                        for tri in getattr(constrained_delaunay_triangles(poly), "geoms", []):
                            (a, b, c) = list(tri.exterior.coords)[:3]
                            w.g(0, "SOLID"); w.g(8, "A-WALL-PATT" if it.layer.startswith("A-WALL") else "A-SECT-PATT")
                            for code, p in zip((10, 11, 12, 13), (a, b, c, c)):
                                w.g(code, p[0]); w.g(code + 10, p[1]); w.g(code + 20, 0.0)
                if not it.stroke:
                    continue
                w.g(0, "POLYLINE"); common(it.layer, it.dash); w.g(66, 1); w.g(70, 1 if it.closed else 0)
                w.g(10, 0.0); w.g(20, 0.0); w.g(30, 0.0)
                for x, y in pts:
                    w.g(0, "VERTEX"); w.g(8, it.layer); w.g(10, x); w.g(20, y); w.g(30, 0.0)
                w.g(0, "SEQEND"); w.g(8, it.layer)
            elif isinstance(it, Arc):
                (cx, cy) = P(it.centre)
                if (it.end_deg - it.start_deg) % 360 == 0:
                    w.g(0, "CIRCLE"); common(it.layer); w.g(10, cx); w.g(20, cy); w.g(30, 0.0); w.g(40, it.radius * f)
                else:
                    w.g(0, "ARC"); common(it.layer); w.g(10, cx); w.g(20, cy); w.g(30, 0.0); w.g(40, it.radius * f)
                    w.g(50, float(it.start_deg % 360)); w.g(51, float(it.end_deg % 360))
            elif isinstance(it, Circle):
                (cx, cy) = P(it.centre)
                w.g(0, "CIRCLE"); common(it.layer); w.g(10, cx); w.g(20, cy); w.g(30, 0.0); w.g(40, it.radius_mm * tscale)
            elif isinstance(it, Text):
                h = {"start": 0, "middle": 1, "end": 2}[it.anchor]
                va = {"base": 0, "middle": 2, "top": 3}[it.valign]
                _text(w, P(it.pos), it.text, it.size_mm * tscale, it.layer, h, va, it.rotation)
        del m
    w.g(0, "ENDSEC")
    w.g(0, "EOF")
    return "\n".join(w.out) + "\n"


def _text(w: _W, p, text, height, layer, h, va, rotation=0.0):
    w.g(0, "TEXT"); w.g(8, layer)
    w.g(10, p[0]); w.g(20, p[1]); w.g(30, 0.0); w.g(40, float(height)); w.g(1, _enc(text))
    if rotation:
        w.g(50, float(rotation))
    if h or va:
        w.g(72, h); w.g(73, va)
        w.g(11, p[0]); w.g(21, p[1]); w.g(31, 0.0)


del arc_points
