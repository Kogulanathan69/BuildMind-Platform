"""SVG writer: one SVG document per sheet, in paper millimetres (Work Package 08)."""
from __future__ import annotations

from xml.sax.saxutils import escape, quoteattr

from app.drawings.model import DASHES, FILLS, Sheet
from app.drawings.render import arc_points, paper_items, weight

FONT_STACK = "'Noto Sans', 'Noto Sans Tamil', 'Noto Sans Sinhala', sans-serif"


def _f(v: float) -> str:
    return f"{v:.3f}".rstrip("0").rstrip(".")


def sheet_svg(sheet: Sheet, meta: dict) -> str:
    W, H = sheet.width_mm, sheet.height_mm

    def Y(y):
        return H - y

    layers: dict[str, list[str]] = {}
    for kind, data, it in paper_items(sheet):
        out = layers.setdefault(it.layer, [])
        stroke = f'stroke="#000" stroke-width="{_f(weight(it))}"'
        dash = getattr(it, "dash", None)
        if dash:
            stroke += f' stroke-dasharray="{",".join(_f(d) for d in DASHES[dash])}"'
        if kind == "line":
            (x1, y1), (x2, y2) = data
            out.append(f'<line x1="{_f(x1)}" y1="{_f(Y(y1))}" x2="{_f(x2)}" y2="{_f(Y(y2))}" {stroke}/>')
        elif kind == "poly":
            pts = " ".join(f"{_f(x)},{_f(Y(y))}" for x, y in data)
            fill = it.fill
            g = FILLS.get(fill) if fill else None
            fill_attr = f'fill="rgb({int(g * 255)},{int(g * 255)},{int(g * 255)})"' if g is not None else 'fill="none"'
            tag = "polygon" if it.closed else "polyline"
            st = stroke if it.stroke and weight(it) > 0 else 'stroke="none"'
            out.append(f'<{tag} points="{pts}" {fill_attr} {st}/>')
        elif kind == "arc":
            c, r, a0, a1 = data
            pts = arc_points(c, r, a0, a1)
            d = "M" + " L".join(f"{_f(x)},{_f(Y(y))}" for x, y in pts)
            out.append(f'<path d="{d}" fill="none" {stroke}/>')
        elif kind == "circle":
            (cx, cy), r = data
            fill = 'fill="#fff"' if it.fill == "white" else 'fill="none"'
            out.append(f'<circle cx="{_f(cx)}" cy="{_f(Y(cy))}" r="{_f(r)}" {fill} {stroke}/>')
        elif kind == "text":
            x, y = data
            anchor = {"start": "start", "middle": "middle", "end": "end"}[it.anchor]
            base = {"base": "alphabetic", "middle": "central", "top": "hanging"}[it.valign]
            rot = f' transform="rotate({_f(-it.rotation)} {_f(x)} {_f(Y(y))})"' if it.rotation else ""
            bold = ' font-weight="700"' if it.bold else ""
            out.append(f'<text x="{_f(x)}" y="{_f(Y(y))}" font-size="{_f(it.size_mm)}" text-anchor="{anchor}" '
                       f'dominant-baseline="{base}"{bold}{rot}>{escape(it.text)}</text>')
    body = "\n".join(f'<g id={quoteattr(layer)} data-layer={quoteattr(layer)}>\n' + "\n".join(items) + "\n</g>"
                     for layer, items in layers.items())
    md = " ".join(f'data-{k}={quoteattr(str(v))}' for k, v in sorted(meta.items()))
    return (f'<?xml version="1.0" encoding="UTF-8"?>\n'
            f'<svg xmlns="http://www.w3.org/2000/svg" width="{_f(W)}mm" height="{_f(H)}mm" viewBox="0 0 {_f(W)} {_f(H)}" '
            f'font-family="{FONT_STACK}" {md} data-sheet={quoteattr(sheet.number)} data-units="mm">\n'
            f'<title>{escape(sheet.number + " " + sheet.title)}</title>\n'
            f'<metadata>{escape(" ".join(f"{k}={v}" for k, v in sorted(meta.items())))}</metadata>\n'
            f'<rect x="0" y="0" width="{_f(W)}" height="{_f(H)}" fill="#fff"/>\n{body}\n</svg>\n')
