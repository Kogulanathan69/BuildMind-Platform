"""View builders: bm-geometry/3.x document -> unified drawing views (Work Package 06).

Every number drawn comes from the document: walls, openings, swings, type marks, furniture, stairs, voids, levels,
section cuts, site elements, envelope and areas. Nothing is a sample or a generic house. Things the document does
not know (foundations, reinforcement, drainage performance, materials) are not drawn; they are stated as notes.
"""
from __future__ import annotations

from math import atan2, cos, degrees, hypot, radians, sin

from app.drawings.model import Arc, Circle, Line, Poly, Text, View
from app.drawings.text import width as text_width

TXT, SMALL, TITLE = 2.5, 1.8, 3.5  # paper mm
DIM_GAP, DIM_STEP = 7.0, 6.0  # paper mm from the building face to the first chain, and between chains
SLAB_M = 0.15  # drawing assumption for slab thickness in sections (not a structural design)


def mm_text(metres: float) -> str:
    return f"{round(metres * 1000):d}"


def level_text(z: float) -> str:
    return f"{'+' if z >= 0 else '−'}{abs(z):.3f}"


def _pts(poly) -> list[tuple[float, float]]:
    return [(p["x"], p["y"]) for p in poly]


def _shapely_poly(points):
    from shapely.geometry import Polygon

    return Polygon(_pts(points) if points and isinstance(points[0], dict) else points)


class Labels:
    """Collision registry for annotation boxes (model units) inside one view."""

    def __init__(self, view: View):
        self.view = view
        self.boxes: list = []
        self.dim_boxes: list = []  # dimension value boxes (both orientations): other dimensions and cut lines keep clear of them

    def box(self, x, y, text, size, anchor="middle", bold=False):
        from shapely.geometry import box

        w = text_width(text, size, bold) * self.view.mm
        h = size * self.view.mm
        x0 = x - (w if anchor == "end" else w / 2 if anchor == "middle" else 0)
        return box(x0, y - h * 0.6, x0 + w, y + h * 0.6)

    def free(self, b) -> bool:
        return not any(b.intersects(o) for o in self.boxes)

    def reserve(self, b) -> None:
        self.boxes.append(b)

    def place(self, candidates, lines, inside=None, sizes=(TXT, 2.2, SMALL), avoid=None) -> bool:
        """Place a block of lines [(text, bold)] at the first free candidate (and smallest acceptable size).

        With `avoid` (e.g. furniture), positions clear of it are tried first at every size.
        """
        passes = [avoid, None] if avoid is not None else [None]
        for av in passes:
            for size in sizes:
                # a label that has to lie over furniture gets a white backing, so it stays readable
                if self._try(candidates, lines, inside, size, av, backing=avoid if av is None else None):
                    return True
        return False

    def _try(self, candidates, lines, inside, size, avoid, backing=None) -> bool:
        if True:
            for cx, cy in candidates:
                step = size * 1.35 * self.view.mm
                top = cy + step * (len(lines) - 1) / 2
                boxes = [self.box(cx, top - i * step, t, size if not b else size * 1.05, bold=b) for i, (t, b) in enumerate(lines)]
                if all(self.free(b) for b in boxes) and (inside is None or all(inside.contains(b) for b in boxes)) and (
                        avoid is None or not any(b.intersects(avoid) for b in boxes)):
                    for b in boxes:
                        if backing is not None and b.intersects(backing):
                            self.view.add(Poly(tuple(b.exterior.coords)[:-1], "A-AREA-IDEN", fill="white", stroke=False))
                    for i, (t, b) in enumerate(lines):
                        self.view.add(Text((cx, top - i * step), t, size * (1.05 if b else 1.0), "A-AREA-IDEN", bold=b))
                    for b in boxes:
                        self.reserve(b)
                    return True
        return False


# ------------------------------------------------------------------------------------------------ geometry helpers
def wall_line(w):
    return (w["start"]["x"], w["start"]["y"]), (w["end"]["x"], w["end"]["y"])


def along(w, d):
    (sx, sy), (ex, ey) = wall_line(w)
    length = hypot(ex - sx, ey - sy) or 1.0
    return sx + (ex - sx) * d / length, sy + (ey - sy) * d / length


def unit(w):
    (sx, sy), (ex, ey) = wall_line(w)
    length = hypot(ex - sx, ey - sy) or 1.0
    return (ex - sx) / length, (ey - sy) / length


def floor_outline(floor):
    from shapely.ops import unary_union

    return unary_union([_shapely_poly(s["polygon"]) for s in floor["spaces"]])


def outer_face(floor):
    ext = max((w["thicknessM"] for w in floor["walls"] if w["kind"] == "EXTERIOR"), default=0.23)
    return floor_outline(floor).buffer(ext / 2, join_style="mitre")


def side_of(w, outline) -> tuple[float, float]:
    """Unit normal of an exterior wall pointing out of the building."""
    ux, uy = unit(w)
    nx, ny = -uy, ux
    mx, my = along(w, hypot(*[a - b for a, b in zip(*wall_line(w))]) / 2)
    from shapely.geometry import Point

    if outline.buffer(1e-6).contains(Point(mx + nx * 0.05, my + ny * 0.05)):
        nx, ny = -nx, -ny
    return nx, ny


def _hatch(poly, spacing: float, angle_deg: float = 45.0):
    """Hatch lines (model units) clipped to a polygon."""
    from shapely.geometry import LineString

    if poly.is_empty:
        return []
    x0, y0, x1, y1 = poly.bounds
    diag = hypot(x1 - x0, y1 - y0)
    cx, cy = (x0 + x1) / 2, (y0 + y1) / 2
    a = radians(angle_deg)
    dx, dy = cos(a), sin(a)
    nx, ny = -dy, dx
    out = []
    k = -diag
    while k <= diag:
        px, py = cx + nx * k, cy + ny * k
        seg = LineString([(px - dx * diag, py - dy * diag), (px + dx * diag, py + dy * diag)]).intersection(poly)
        for part in getattr(seg, "geoms", [seg]):
            if part.geom_type == "LineString" and part.length > 1e-6:
                (ax, ay), (bx, by) = part.coords[0], part.coords[-1]
                out.append(((ax, ay), (bx, by)))
        k += spacing
    return out


def _rings(geom):
    for part in getattr(geom, "geoms", [geom]):
        if part.is_empty or part.geom_type != "Polygon":
            continue
        yield tuple(part.exterior.coords)[:-1]
        for hole in part.interiors:
            yield tuple(hole.coords)[:-1]


# ------------------------------------------------------------------------------------------------ dimensions
def dim_chain(view: View, labels: Labels, points: list[float], side: str, face: float, tier: int, span=None) -> None:
    """A chain of linear dimensions along one side of the building. Values are millimetres.

    side: S/N dimension x positions below/above (face = y of the face); W/E dimension y positions (face = x).
    """
    from shapely.geometry import box

    raw = sorted({round(p, 4) for p in points})
    merge = 0.12 if tier == 0 else 0.24  # wall-thickness slivers are merged into the neighbouring dimension
    pts: list[float] = []
    for p in raw:
        if pts and p - pts[-1] < merge and p != raw[-1]:
            continue
        if pts and p - pts[-1] < merge:
            pts[-1] = p
            continue
        pts.append(p)
    if len(pts) < 2:
        return
    m = view.mm
    sign = -1 if side in ("S", "W") else 1
    off = face + sign * (DIM_GAP + tier * DIM_STEP) * m
    ext0 = face + sign * 1.5 * m
    ext1 = off + sign * 1.5 * m
    horizontal = side in ("S", "N")

    def P(u, v):
        return (u, v) if horizontal else (v, u)

    view.add(Line(P(pts[0], off), P(pts[-1], off), "A-ANNO-DIMS"))
    for u in pts:
        view.add(Line(P(u, ext0), P(u, ext1), "A-ANNO-DIMS"))
        t = 1.2 * m
        view.add(Line(P(u - t, off - t), P(u + t, off + t), "A-ANNO-DIMS", weight=0.35))  # architectural tick
    # text on the outer side of the line; alternate segments step further out when the value does not fit
    valign = {"S": "top", "N": "base", "W": "base", "E": "top"}[side]
    for i, (a, b) in enumerate(zip(pts, pts[1:])):
        value = mm_text(b - a)
        size = SMALL if tier == 0 else TXT * 0.8
        w = text_width(value, size) * m
        tight = w > (b - a) - 0.6 * m
        v = off + sign * (1.0 + (size + 0.6 if tight and i % 2 else 0.0)) * m
        mid = (a + b) / 2

        def label_box(v, mid=mid, w=w, size=size):
            # conservative box covering the glyphs whichever way the text is anchored
            half_l, half_t = w / 2, size * m
            return (box(mid - half_l, v - half_t, mid + half_l, v + half_t) if horizontal
                    else box(v - half_t, mid - half_l, v + half_t, mid + half_l))

        for _ in range(4):  # step the value outward until it clears every earlier dimension value
            if not any(label_box(v).intersects(other) for other in labels.dim_boxes):
                break
            v += sign * (size + 0.6) * m
        labels.dim_boxes.append(label_box(v))
        if horizontal:
            view.add(Text((mid, v), value, size, "A-ANNO-DIMS", "middle", valign))
            labels.reserve(labels.box(mid, v + sign * size * m * 0.5, value, size))
        else:
            view.add(Text((v, mid), value, size, "A-ANNO-DIMS", "middle", valign, rotation=90.0))


# ------------------------------------------------------------------------------------------------ plan symbols
def _door(view: View, w, o, spaces_by_id, labels, outline):
    ux, uy = unit(w)
    t = w["thicknessM"]
    hinge = along(w, o["offsetM"])
    other = along(w, o["offsetM"] + o["widthM"])
    into = o["swing"]["intoSpaceId"] if o.get("swing") else None
    nx, ny = -uy, ux
    if into and into in spaces_by_id:
        c = _shapely_poly(spaces_by_id[into]["polygon"]).representative_point()
        if (c.x - hinge[0]) * nx + (c.y - hinge[1]) * ny < 0:
            nx, ny = -nx, -ny
    elif w["kind"] == "EXTERIOR":
        ox, oy = side_of(w, outline)
        nx, ny = -ox, -oy  # exterior doors swing into the building
    face = (hinge[0] + nx * t / 2, hinge[1] + ny * t / 2)
    width = o["widthM"]
    leaf_end = (face[0] + nx * width, face[1] + ny * width)
    view.add(Line(face, leaf_end, "A-DOOR", weight=0.35))
    a0 = degrees(atan2(leaf_end[1] - face[1], leaf_end[0] - face[0]))
    a1 = degrees(atan2(other[1] + ny * t / 2 - face[1], other[0] + nx * t / 2 - face[0]))
    sweep = (a1 - a0) % 360
    start, end = (a0, a1) if sweep <= 180 else (a1, a0)
    view.add(Arc(face, width, start, end, "A-DOOR", weight=0.13))
    # jamb lines
    for p in (hinge, other):
        view.add(Line((p[0] - nx * t / 2, p[1] - ny * t / 2), (p[0] + nx * t / 2, p[1] + ny * t / 2), "A-DOOR"))
    mid = ((hinge[0] + other[0]) / 2 - nx * (t / 2 + 2.6 * view.mm), (hinge[1] + other[1]) / 2 - ny * (t / 2 + 2.6 * view.mm))
    _mark(view, labels, mid, o["typeMark"])


def _window(view: View, w, o, labels, outline):
    ux, uy = unit(w)
    t = w["thicknessM"]
    a = along(w, o["offsetM"])
    b = along(w, o["offsetM"] + o["widthM"])
    nx, ny = -uy, ux
    for k in (-0.5, -0.08, 0.08, 0.5):
        view.add(Line((a[0] + nx * t * k, a[1] + ny * t * k), (b[0] + nx * t * k, b[1] + ny * t * k), "A-GLAZ",
                      weight=0.18 if abs(k) < 0.4 else 0.25))
    for p in (a, b):
        view.add(Line((p[0] - nx * t / 2, p[1] - ny * t / 2), (p[0] + nx * t / 2, p[1] + ny * t / 2), "A-GLAZ"))
    if w["kind"] == "EXTERIOR":
        ox, oy = side_of(w, outline)
    else:
        ox, oy = nx, ny
    mid = ((a[0] + b[0]) / 2 + ox * (t / 2 + 2.8 * view.mm), (a[1] + b[1]) / 2 + oy * (t / 2 + 2.8 * view.mm))
    _mark(view, labels, mid, o["typeMark"], box=True)


def _mark(view: View, labels: Labels, pos, mark: str, box: bool = False):
    m = view.mm
    r = 2.0
    if box:
        view.add(Poly(((pos[0] - r * m, pos[1] - 1.3 * m), (pos[0] + r * m, pos[1] - 1.3 * m),
                       (pos[0] + r * m, pos[1] + 1.3 * m), (pos[0] - r * m, pos[1] + 1.3 * m)), "A-ANNO-SYMB", weight=0.13, fill="white"))
    else:
        view.add(Circle(pos, r, "A-ANNO-SYMB", fill="white"))
    view.add(Text(pos, mark, SMALL * 0.9, "A-ANNO-SYMB"))
    labels.reserve(labels.box(pos[0], pos[1], "MMMM", SMALL))


FIXTURES = {"toilet", "washbasin", "shower", "sink", "stove", "kitchenCounter", "refrigerator", "washingMachine"}


def _furniture(view: View, it, room=None):
    """Plan symbol for one placed item. The item's footprint comes from the document; the detail drawn inside it
    faces away from the nearest wall of its room (pillows, sofa back, cistern)."""
    x0, y0, x1, y1 = it["x0"], it["y0"], it["x1"], it["y1"]
    layer = "A-FIXT" if it["item"] in FIXTURES else "A-FURN"
    box = ((x0, y0), (x1, y0), (x1, y1), (x0, y1))
    kind = it["item"]
    w, d = x1 - x0, y1 - y0
    cx, cy = (x0 + x1) / 2, (y0 + y1) / 2
    rx0, ry0, rx1, ry1 = room if room else (x0, y0, x1, y1)
    gaps = {"left": x0 - rx0, "right": rx1 - x1, "bottom": y0 - ry0, "top": ry1 - y1}

    def back(sides):
        return min(sides, key=lambda k: gaps[k])

    def strip(side, a, b, inset=0.0):
        """Rectangle between depths a and b measured from one side of the item."""
        if side == "left":
            return x0 + a, y0 + inset, x0 + b, y1 - inset
        if side == "right":
            return x1 - b, y0 + inset, x1 - a, y1 - inset
        if side == "bottom":
            return x0 + inset, y0 + a, x1 - inset, y0 + b
        return x0 + inset, y1 - b, x1 - inset, y1 - a

    def rect(r, weight=0.13):
        view.add(Poly(((r[0], r[1]), (r[2], r[1]), (r[2], r[3]), (r[0], r[3])), layer, fill=None, weight=weight))

    def circle(x, y, radius):
        view.add(Arc((x, y), radius, 0, 360, layer))

    if kind == "sink":
        rect((x0, y0, x1, y1))
        rect((x0 + w * 0.12, y0 + d * 0.15, x1 - w * 0.12, y1 - d * 0.15))
        circle(cx, cy, min(w, d) * 0.08)
        return
    if kind == "stove":
        rect((x0, y0, x1, y1))
        for dx in (-0.22, 0.22):
            for dy in (-0.22, 0.22):
                circle(cx + dx * w, cy + dy * d, min(w, d) * 0.13)
        return
    view.add(Poly(box, layer, fill=None))
    if kind in ("doubleBed", "singleBed"):
        head = back(("bottom", "top") if d >= w else ("left", "right"))
        across = w if head in ("bottom", "top") else d
        count = 2 if kind == "doubleBed" else 1
        px0, py0, px1, py1 = strip(head, 0.12, 0.45, 0.1)
        for i in range(count):
            if head in ("bottom", "top"):
                step = (across - 0.2) / count
                rect((px0 + i * step + 0.03, py0, px0 + (i + 1) * step - 0.03, py1))
            else:
                step = (across - 0.2) / count
                rect((px0, py0 + i * step + 0.03, px1, py0 + (i + 1) * step - 0.03))
        fold = strip(head, 0.62, 0.74)
        rect(fold)
    elif kind == "sofa":
        side = back(("bottom", "top") if w >= d else ("left", "right"))
        rect(strip(side, 0.0, 0.2))
        along_x = side in ("bottom", "top")
        for edge in (("left", "right") if along_x else ("bottom", "top")):
            rect(strip(edge, 0.0, 0.18))
        for k in (1, 2):
            if along_x:
                x = x0 + 0.18 + (w - 0.36) * k / 3
                view.add(Line((x, y0 + 0.2 if side == "bottom" else y0), (x, y1 if side == "bottom" else y1 - 0.2), layer))
            else:
                y = y0 + 0.18 + (d - 0.36) * k / 3
                view.add(Line((x0 + 0.2 if side == "left" else x0, y), (x1 if side == "left" else x1 - 0.2, y), layer))
    elif kind == "toilet":
        side = back(("bottom", "top") if d >= w else ("left", "right"))
        rect(strip(side, 0.0, 0.2))
        bx0, by0, bx1, by1 = strip(side, 0.2, max(w, d))
        mx, my = (bx0 + bx1) / 2, (by0 + by1) / 2
        radius = min(bx1 - bx0, by1 - by0) * 0.42
        circle(mx, my, radius)
        circle(mx, my, radius * 0.6)
    elif kind == "washbasin":
        circle(cx, cy, min(w, d) * 0.36)
        circle(cx, cy, min(w, d) * 0.07)
    elif kind == "shower":
        view.add(Line((x0, y0), (x1, y1), layer))
        view.add(Line((x0, y1), (x1, y0), layer))
        circle(cx, cy, min(w, d) * 0.08)
    elif kind == "wardrobe":
        view.add(Line((x0, y0), (x1, y1), layer, dash="hidden"))
        view.add(Line((x0, y1), (x1, y0), layer, dash="hidden"))
    elif kind == "refrigerator":
        view.add(Line((x0, y0), (x1, y1), layer))
    elif kind == "washingMachine":
        circle(cx, cy, min(w, d) * 0.34)
        circle(cx, cy, min(w, d) * 0.2)
    elif kind == "tvUnit":
        side = back(("bottom", "top") if w >= d else ("left", "right"))
        rect(strip(side, 0.08, 0.14, 0.2))
    elif kind == "car":
        view.add(Poly(((x0 + 0.15, y0 + 0.4), (x1 - 0.15, y0 + 0.4), (x1 - 0.15, y1 - 0.4), (x0 + 0.15, y1 - 0.4)), layer, fill=None))


# ------------------------------------------------------------------------------------------------ plan
def plan_view(doc: dict, level: int, scale: int) -> View:
    from shapely.geometry import LineString, Polygon, box
    from shapely.ops import unary_union

    floor = next(f for f in doc["floors"] if f["level"] == level)
    lv = next(l for l in doc["levels"] if l["level"] == level)
    view = View(f"plan-{level}", f"{lv['name']} plan", "PLAN", scale, level=level,
                subtitle=f"FFL {level_text(lv['finishedFloorLevelM'])}")
    labels = Labels(view)
    spaces = {s["id"]: s for s in floor["spaces"]}
    walls = {w["id"]: w for w in floor["walls"]}
    outline = floor_outline(floor)
    face = outer_face(floor)

    # courtyards and voids first (under everything)
    for v in doc.get("voids", []):
        if v["level"] != level:
            continue
        ring = tuple(_pts(v["polygon"]))
        if v["kind"] == "COURTYARD":
            view.add(Poly(ring, "A-SITE-COUR", fill="court", stroke=False))
            for a, b in _hatch(Polygon(ring), 0.6, 45):
                view.add(Line(a, b, "A-SITE-COUR", weight=0.09))
            c = Polygon(ring).representative_point()
            labels.place([(c.x, c.y)], [("OPEN COURTYARD", True), (f"{v['areaM2']:.2f} m² (not floor area)", False)])
        else:
            view.add(Poly(ring, "A-VOID", dash="dashed", fill=None))
            view.add(Line(ring[0], ring[2], "A-VOID", dash="dashed"))
            view.add(Line(ring[1], ring[3], "A-VOID", dash="dashed"))

    # walls: union of wall bodies (square caps close corners) minus opening gaps; cut poché
    bodies = []
    gaps = []
    for w in floor["walls"]:
        (sx, sy), (ex, ey) = wall_line(w)
        bodies.append(LineString([(sx, sy), (ex, ey)]).buffer(w["thicknessM"] / 2, cap_style="square", join_style="mitre"))
    for o in floor["openings"]:
        w = walls[o["wallId"]]
        a, b = along(w, o["offsetM"]), along(w, o["offsetM"] + o["widthM"])
        gaps.append(LineString([a, b]).buffer(w["thicknessM"] / 2 + 0.01, cap_style="flat"))
    poche = unary_union(bodies).difference(unary_union(gaps)) if bodies else None
    if poche is not None:
        for part in getattr(poche, "geoms", [poche]):
            if part.geom_type != "Polygon":
                continue
            view.add(Poly(tuple(part.exterior.coords)[:-1], "A-WALL", fill="poche", weight=0.5))
            for hole in part.interiors:
                view.add(Poly(tuple(hole.coords)[:-1], "A-WALL", fill="white", weight=0.35))

    # furniture and fixtures
    for it in floor.get("furniture", []):
        owner = spaces.get(it.get("spaceId"))
        _furniture(view, it, _shapely_poly(owner["polygon"]).bounds if owner else None)

    # openings
    for o in floor["openings"]:
        w = walls[o["wallId"]]
        if o["kind"] == "door":
            _door(view, w, o, spaces, labels, outline)
        else:
            _window(view, w, o, labels, outline)

    # stairs
    for st in doc.get("stairs", []):
        if st["fromLevel"] == level:
            _stair_plan(view, labels, st, lower=True)
        elif st["toLevel"] == level:
            _stair_plan(view, labels, st, lower=False)

    # room labels: name, area (clear), clear dimensions in mm
    furn = unary_union([box(i["x0"], i["y0"], i["x1"], i["y1"]) for i in floor.get("furniture", [])]) if floor.get("furniture") else None
    from shapely.ops import polylabel

    for s in sorted(floor["spaces"], key=lambda s: -s["polygonAreaM2"]):
        poly = _shapely_poly(s["polygon"])
        thick = max((walls[w]["thicknessM"] for w in s["wallIds"] if w in walls), default=0.115)
        clear = poly.buffer(-thick / 2, join_style="mitre")
        if s["category"] == "STAIR":
            continue
        cx, cy = poly.bounds[2] - poly.bounds[0], poly.bounds[3] - poly.bounds[1]
        x0, y0, x1, y1 = clear.bounds
        lines = [(s["name"].upper(), True)]
        if s["category"] == "ROOM":
            lines += [(f"{clear.area:.2f} m²", False), (f"{mm_text(x1 - x0)} × {mm_text(y1 - y0)}", False)]
        p = polylabel(clear, tolerance=0.05) if clear.geom_type == "Polygon" else clear.representative_point()
        free = clear.difference(furn) if furn is not None else clear
        cands = [(p.x, p.y)]
        if free.geom_type in ("Polygon", "MultiPolygon") and not free.is_empty:
            biggest = max(getattr(free, "geoms", [free]), key=lambda g: g.area)
            if biggest.geom_type == "Polygon":
                q = polylabel(biggest, tolerance=0.05)
                cands.insert(0, (q.x, q.y))
        x0c, y0c, x1c, y1c = clear.bounds
        grid = [(x0c + (x1c - x0c) * i / 6, y0c + (y1c - y0c) * j / 6) for j in range(1, 6) for i in range(1, 6)]
        cands += [(p.x, p.y + d * view.mm) for d in (4, -4, 8, -8)] + sorted(grid, key=lambda q: hypot(q[0] - p.x, q[1] - p.y))
        if not labels.place(cands, lines, inside=clear, avoid=furn):
            labels.place(cands, lines[:1], inside=None)
        del cx, cy

    # three-tier dimension chains (mm) on each side, outside the outer face
    _plan_dimensions(view, labels, floor, face)

    # section markers at the exact cut positions, elevation reference markers
    fx0, fy0, fx1, fy1 = face.bounds
    ext = (DIM_GAP + 3.4 * DIM_STEP) * view.mm
    for cut in doc.get("sectionCuts", []):
        _section_marker(view, cut, (fx0 - ext, fy0 - ext, fx1 + ext, fy1 + ext), labels)
    _elevation_markers(view, (fx0 - ext - 6 * view.mm, fy0 - ext - 6 * view.mm, fx1 + ext + 6 * view.mm, fy1 + ext + 6 * view.mm))
    return view


def _plan_dimensions(view: View, labels: Labels, floor, face):
    from shapely.geometry import LineString

    x0, y0, x1, y1 = face.bounds
    walls = {w["id"]: w for w in floor["walls"]}
    outline = floor_outline(floor)
    ext = [w for w in floor["walls"] if w["kind"] == "EXTERIOR"]
    for side, (dx, dy) in (("S", (0, -1)), ("N", (0, 1)), ("W", (-1, 0)), ("E", (1, 0))):
        facing = [w for w in ext if side_of(w, outline) == (dx, dy) or (abs(side_of(w, outline)[0] - dx) < 1e-6 and abs(side_of(w, outline)[1] - dy) < 1e-6)]
        horizontal = side in ("S", "N")
        tier0, tier1 = [], []
        for w in facing:
            (sx, sy), (ex2, ey2) = wall_line(w)
            t = w["thicknessM"] / 2
            lo, hi = (min(sx, ex2) - t, max(sx, ex2) + t) if horizontal else (min(sy, ey2) - t, max(sy, ey2) + t)
            tier1 += [lo, hi]
            tier0 += [lo, hi]
            for o in floor["openings"]:
                if o["wallId"] != w["id"]:
                    continue
                a, b = along(w, o["offsetM"]), along(w, o["offsetM"] + o["widthM"])
                tier0 += [a[0], b[0]] if horizontal else [a[1], b[1]]
        # interior walls that meet the facing exterior walls (room divisions)
        for w in floor["walls"]:
            if w["kind"] != "INTERIOR":
                continue
            (sx, sy), (ex2, ey2) = wall_line(w)
            line = LineString([(sx, sy), (ex2, ey2)])
            for f in facing:
                if line.distance(LineString(wall_line(f))) < 1e-6 and (abs(sx - ex2) < 1e-9 if horizontal else abs(sy - ey2) < 1e-9):
                    tier1.append(sx if horizontal else sy)
        overall = [x0, x1] if horizontal else [y0, y1]
        facev = {"S": y0, "N": y1, "W": x0, "E": x1}[side]
        if facing:
            dim_chain(view, labels, tier0, side, facev, 0)
            dim_chain(view, labels, sorted(set(tier1 + overall)), side, facev, 1)
        dim_chain(view, labels, overall, side, facev, 2)
    del walls


def _section_marker(view: View, cut, box, labels: Labels | None = None):
    from shapely.geometry import LineString

    x0, y0, x1, y1 = box
    m = view.mm
    if cut["axis"] == "X":
        a, b = (x0, cut["atM"]), (x1, cut["atM"])
        look = (0, 1)
    else:
        a, b = (cut["atM"], y0), (cut["atM"], y1)
        look = (1, 0)
    # the cut line is interrupted where it would run through a dimension value, so no figure is struck through
    pieces = [LineString([a, b])]
    for blocked in (labels.dim_boxes if labels else []):
        gap = blocked.buffer(0.4 * m)
        pieces = [part for piece in pieces for part in getattr(piece.difference(gap), "geoms", [piece.difference(gap)])]
    for piece in pieces:
        if piece.geom_type == "LineString" and piece.length > 1e-6:
            view.add(Line(tuple(piece.coords[0]), tuple(piece.coords[-1]), "A-SECT", weight=0.25, dash="center"))
    letter = cut["id"].split("-")[0]
    for p in (a, b):
        view.add(Circle(p, 3.2, "A-ANNO-SYMB", fill="white"))
        view.add(Text(p, letter, TXT, "A-ANNO-SYMB", bold=True))
        tip = (p[0] + look[0] * 6 * m, p[1] + look[1] * 6 * m)
        side = (look[1] * 2 * m, -look[0] * 2 * m)
        view.add(Poly(((p[0] + look[0] * 3.2 * m + side[0], p[1] + look[1] * 3.2 * m + side[1]), tip,
                       (p[0] + look[0] * 3.2 * m - side[0], p[1] + look[1] * 3.2 * m - side[1])), "A-ANNO-SYMB", fill="poche"))


ELEVATIONS = (("S", "E1", (0, -1)), ("E", "E2", (1, 0)), ("N", "E3", (0, 1)), ("W", "E4", (-1, 0)))


def _elevation_markers(view: View, box):
    x0, y0, x1, y1 = box
    m = view.mm
    pos = {"S": ((x0 + x1) / 2, y0), "N": ((x0 + x1) / 2, y1), "W": (x0, (y0 + y1) / 2), "E": (x1, (y0 + y1) / 2)}
    for side, mark, (dx, dy) in ELEVATIONS:
        cx, cy = pos[side]
        # triangle pointing at the building
        tip = (cx - dx * 4 * m, cy - dy * 4 * m)
        base = ((cx + dy * 3 * m, cy - dx * 3 * m), (cx - dy * 3 * m, cy + dx * 3 * m))
        view.add(Poly((tip, *base), "A-ANNO-SYMB", fill="poche"))
        view.add(Text((cx + dx * 3 * m, cy + dy * 3 * m), mark, SMALL, "A-ANNO-SYMB", bold=True))


def _stair_plan(view: View, labels: Labels, st: dict, lower: bool):
    m = view.mm
    cut_h = 1.2  # plan cut plane above the floor (drawing convention)
    for f in st["flights"]:
        for i, line in enumerate(f["treadLines"]):
            a, b = (line[0]["x"], line[0]["y"]), (line[1]["x"], line[1]["y"])
            h = f["baseHeightM"] + (i + 1) * st["riserHeightM"]
            above = lower and h > cut_h + 1e-9
            view.add(Line(a, b, "A-STRS-ABOVE" if above else "A-STRS", dash="hidden" if above else None))
        # flight sides
        first, last = f["treadLines"][0], f["treadLines"][-1]
        for k in (0, 1):
            view.add(Line((first[k]["x"], first[k]["y"]), (last[k]["x"], last[k]["y"]), "A-STRS"))
    for land in st["landings"]:
        view.add(Poly(tuple(_pts(land["polygon"])), "A-STRS-ABOVE" if lower else "A-STRS", fill=None,
                      dash="hidden" if lower else None))
    f1 = st["flights"][0]
    if lower:
        # UP arrow from the first riser along flight 1 to the cut, then the break line
        s, e = (f1["startCentre"]["x"], f1["startCentre"]["y"]), (f1["endCentre"]["x"], f1["endCentre"]["y"])
        n_cut = max(1, min(f1["risers"] - 1, int(cut_h / st["riserHeightM"])))
        frac = n_cut / max(1, f1["risers"] - 1)
        cut_pt = (s[0] + (e[0] - s[0]) * frac, s[1] + (e[1] - s[1]) * frac)
        _arrow(view, s, cut_pt, "A-STRS")
        lab = (s[0] - (e[0] - s[0]) * 0.0, s[1])
        view.add(Text(lab, "UP", SMALL, "A-STRS", bold=True))
        line = f1["treadLines"][min(n_cut, len(f1["treadLines"]) - 1)]
        a, b = (line[0]["x"], line[0]["y"]), (line[1]["x"], line[1]["y"])
        dx, dy = b[0] - a[0], b[1] - a[1]
        ux, uy = e[0] - s[0], e[1] - s[1]
        L = hypot(ux, uy) or 1.0
        ux, uy = ux / L * 0.25, uy / L * 0.25
        zig = (a, (a[0] + dx * 0.45 + ux, a[1] + dy * 0.45 + uy), (a[0] + dx * 0.55 - ux, a[1] + dy * 0.55 - uy), b)
        view.add(Poly(zig, "A-STRS", closed=False, weight=0.25))
    else:
        last = st["flights"][-1]
        s, e = (last["endCentre"]["x"], last["endCentre"]["y"]), (last["startCentre"]["x"], last["startCentre"]["y"])
        _arrow(view, s, e, "A-STRS")
        view.add(Text(s, "DN", SMALL, "A-STRS", bold=True))
    note = f"{st['riserCount']} R @ {st['riserHeightM'] * 1000:.0f} · G {st['goingM'] * 1000:.0f}"
    c = st["flights"][0]["startCentre"]
    labels.reserve(labels.box(c["x"], c["y"], "UP", SMALL))
    del m, note


def _arrow(view: View, a, b, layer):
    view.add(Line(a, b, layer, weight=0.18))
    dx, dy = b[0] - a[0], b[1] - a[1]
    L = hypot(dx, dy) or 1.0
    ux, uy = dx / L, dy / L
    s = 1.6 * view.mm
    view.add(Poly((b, (b[0] - ux * s * 1.8 + uy * s * 0.7, b[1] - uy * s * 1.8 - ux * s * 0.7),
                   (b[0] - ux * s * 1.8 - uy * s * 0.7, b[1] - uy * s * 1.8 + ux * s * 0.7)), layer, fill="poche"))


# ------------------------------------------------------------------------------------------------ site plan
def site_view(doc: dict, scale: int, evidence: dict | None = None) -> View:
    from shapely.geometry import LineString, Polygon

    view = View("site", "Site plan", "SITE", scale)
    labels = Labels(view)
    m = view.mm
    site = doc.get("site")
    ground = next(f for f in doc["floors"] if f["level"] == 0)
    face = outer_face(ground)
    if site:
        ring = [(p["x"], p["y"]) for p in site["parcel"]]
        parcel = Polygon(ring)
        # road along confirmed FRONT edges (graphic only; road width is not surveyed)
        for e in site["edges"]:
            a, b = ring[e["index"]], ring[(e["index"] + 1) % len(ring)]
            if e["role"] == "FRONT":
                line = LineString([a, b])
                road = line.buffer(6.0, cap_style="flat", single_sided=True)
                if road.intersection(parcel).area > 1e-6:
                    road = line.buffer(-6.0, cap_style="flat", single_sided=True)
                view.add(Poly(tuple(road.exterior.coords)[:-1], "A-SITE-ROAD", fill="road", weight=0.18))
                c = road.centroid
                ang = degrees(atan2(b[1] - a[1], b[0] - a[0]))
                ang = ang - 180 if ang > 90 else ang + 180 if ang < -90 else ang
                labels.place([(c.x, c.y)], [("ROAD (CONFIRMED FRONTAGE)", True), ("width not surveyed", False)])
                del ang
        view.add(Poly(tuple(ring), "A-SITE-BNDY", fill=None, dash="border", weight=0.5))
        for e in site["edges"]:
            a, b = ring[e["index"]], ring[(e["index"] + 1) % len(ring)]
            mid = ((a[0] + b[0]) / 2, (a[1] + b[1]) / 2)
            nx, ny = (b[1] - a[1]), -(b[0] - a[0])
            L = hypot(nx, ny) or 1.0
            nx, ny = nx / L, ny / L
            from shapely.geometry import Point

            if parcel.contains(Point(mid[0] + nx * 0.1, mid[1] + ny * 0.1)):
                nx, ny = -nx, -ny
            pos = (mid[0] + nx * 4 * m, mid[1] + ny * 4 * m)
            ang = degrees(atan2(b[1] - a[1], b[0] - a[0]))
            if ang > 90 or ang < -90:
                ang += 180
            view.add(Text(pos, f"{mm_text(e['lengthM'])} ({e['role']})", SMALL, "A-ANNO-DIMS", rotation=round(ang % 360, 6)))
    env = doc.get("envelope")
    if env:
        for part in env["parts"]:
            pts = tuple((p["x"], p["y"]) for p in part)
            view.add(Poly(pts, "A-SITE-ENVL", fill=None, dash="dashed"))
        if site and env["parts"]:
            envp = Polygon([(p["x"], p["y"]) for p in env["parts"][0]])
            ring = [(p["x"], p["y"]) for p in site["parcel"]]
            for e in site["edges"]:
                a, b = ring[e["index"]], ring[(e["index"] + 1) % len(ring)]
                line = LineString([a, b])
                d = line.distance(envp)
                if d > 0.05:
                    mid = line.interpolate(0.5, normalized=True)
                    near = envp.exterior.interpolate(envp.exterior.project(mid))
                    view.add(Line((mid.x, mid.y), (near.x, near.y), "A-ANNO-DIMS", dash="hidden"))
                    pos = ((mid.x + near.x) / 2, (mid.y + near.y) / 2)
                    labels.place([pos, (pos[0], pos[1] + 3 * m)], [(f"SETBACK {mm_text(d)}", False)], sizes=(SMALL,))
    # building: ground floor outer face (solid) and upper floors (dashed)
    for part in getattr(face, "geoms", [face]):
        view.add(Poly(tuple(part.exterior.coords)[:-1], "A-SITE-BLDG", fill="site-building", weight=0.5))
        for hole in part.interiors:
            view.add(Poly(tuple(hole.coords)[:-1], "A-SITE-COUR", fill="court", weight=0.35))
    for f in doc["floors"]:
        if f["level"] > 0:
            up = outer_face(f)
            for part in getattr(up, "geoms", [up]):
                view.add(Poly(tuple(part.exterior.coords)[:-1], "A-SITE-BLDG", fill=None, dash="hidden", weight=0.25))
    for el in doc.get("siteElements", []):
        pts = tuple((p["x"], p["y"]) for p in el["polygon"])
        view.add(Poly(pts, "A-SITE-PARK", fill=None, weight=0.25))
        c = Polygon(pts).representative_point()
        labels.place([(c.x, c.y)], [({"PARKING_BAY": "P", "DRIVEWAY": "DRIVEWAY"}.get(el["kind"], "PATH"), True)], sizes=(SMALL,))
    c = face.representative_point()
    labels.place([(c.x, c.y)], [("PROPOSED HOUSE", True), (f"{len(doc['floors'])} storey(s)", False)])
    _north_arrow(view, site)
    return view


def _north_arrow(view: View, site):
    x0, y0, x1, y1 = view.bounds()
    m = view.mm
    c = (x1 + 10 * m, y1 - 10 * m)
    view.add(Circle(c, 7.0, "A-ANNO-SYMB"))
    if site and site.get("northBearingDeg") is not None:
        b = radians(site["northBearingDeg"])
        ux, uy = sin(b), cos(b)  # bearing measured clockwise from drawing +y
        tip = (c[0] + ux * 6 * m, c[1] + uy * 6 * m)
        tail = (c[0] - ux * 6 * m, c[1] - uy * 6 * m)
        side = (uy * 2.2 * m, -ux * 2.2 * m)
        view.add(Poly((tip, (tail[0] + side[0], tail[1] + side[1]), c), "A-ANNO-SYMB", fill="poche"))
        view.add(Poly((tip, (tail[0] - side[0], tail[1] - side[1]), c), "A-ANNO-SYMB", fill="white"))
        view.add(Text((tip[0] + ux * 3 * m, tip[1] + uy * 3 * m), "N", TXT, "A-ANNO-SYMB", bold=True))
        reference = site.get("northReference") or "GRID"
        view.add(Text((c[0], c[1] - 9.5 * m), f"{reference} NORTH {site['northBearingDeg']:.1f}°", SMALL, "A-ANNO-SYMB"))
        if reference == "GRID":  # the bearing is that of the land coordinate frame; no declination or convergence is applied
            view.add(Text((c[0], c[1] - 12.5 * m), "(NOT TRUE NORTH)", SMALL, "A-ANNO-SYMB"))
    else:
        view.add(Text(c, "NORTH NOT", SMALL, "A-ANNO-SYMB"))
        view.add(Text((c[0], c[1] - 3 * m), "ESTABLISHED", SMALL, "A-ANNO-SYMB"))


# ------------------------------------------------------------------------------------------------ elevations
def _heights(doc):
    levels = sorted(doc["levels"], key=lambda l: l["level"])
    tops = {}
    for l in levels:
        tops[l["level"]] = (l["finishedFloorLevelM"], l["finishedFloorLevelM"] + l["floorToFloorM"])
    return levels, tops, doc["roof"]["parapetM"]


def elevation_views(doc: dict, scale: int) -> list[View]:
    from shapely.geometry import Point, box
    from shapely.ops import unary_union

    levels, tops, parapet = _heights(doc)
    outlines = {f["level"]: floor_outline(f) for f in doc["floors"]}
    front = _front_direction(doc)
    names = {"S": "South", "N": "North", "E": "East", "W": "West"}
    out = []
    for side, mark, (dx, dy) in ELEVATIONS:
        def u_of(x, y):
            return {"S": x, "N": -x, "E": y, "W": -y}[side]

        def depth_of(x, y):  # distance from the viewer (smaller = nearer)
            return {"S": y, "N": -y, "E": -x, "W": x}[side]

        title = f"{names[side]} elevation ({mark})" + (" — road front" if front == side else "")
        view = View(f"elev-{side}", title, "ELEVATION", scale)
        faces = []  # (depth, polygon in (u, z), floor level, wall)
        for f in doc["floors"]:
            z0, z1 = tops[f["level"]]
            if f["level"] == 0:
                z0 = 0.0
            outline = outlines[f["level"]]
            above = outlines.get(f["level"] + 1)
            for w in f["walls"]:
                if w["kind"] != "EXTERIOR" or side_of(w, outline) != (dx, dy) and not (
                        abs(side_of(w, outline)[0] - dx) < 1e-6 and abs(side_of(w, outline)[1] - dy) < 1e-6):
                    continue
                (sx, sy), (ex, ey) = wall_line(w)
                t = w["thicknessM"] / 2
                ua, ub = sorted((u_of(sx, sy), u_of(ex, ey)))
                ua, ub = ua - t, ub + t
                mid = ((sx + ex) / 2, (sy + ey) / 2)
                covered = above is not None and above.buffer(0.01).contains(Point(mid))
                top = z1 + (parapet if not covered else 0.0)
                d = depth_of(sx, sy) - (t if side in ("S", "W") else -t) * 0
                faces.append((round(d, 4), box(ua, z0, ub, top), f["level"], w))
        if not faces:
            continue
        # merge faces at equal depth (no artificial joints), then hide what nearer faces cover
        depths = sorted({d for d, *_ in faces})
        merged = {d: unary_union([p for dd, p, *_ in faces if dd == d]) for d in depths}
        nearer = None
        visible = {}
        for d in depths:
            vis = merged[d] if nearer is None else merged[d].difference(nearer)
            visible[d] = vis
            nearer = merged[d] if nearer is None else nearer.union(merged[d])
        for i, d in enumerate(depths):
            weight = 0.5 if i == 0 else 0.35
            for ring in _rings(visible[d].buffer(0)):
                view.add(Poly(ring, "A-ELEV-OTLN" if i == 0 else "A-ELEV", fill="white", weight=weight))
            if i > 0:  # recessed planes: light shading shows the depth step of the actual footprint
                for a, b in _hatch(visible[d].buffer(0), 0.45, 60):
                    view.add(Line(a, b, "A-ELEV-FIN", weight=0.05))
        _articulation(view, faces, visible, levels, tops, parapet)
        # openings at their true positions, clipped to what is visible
        for d, poly, lvl, w in faces:
            f = next(f for f in doc["floors"] if f["level"] == lvl)
            ffl = tops[lvl][0]
            for o in f["openings"]:
                if o["wallId"] != w["id"]:
                    continue
                a, b = along(w, o["offsetM"]), along(w, o["offsetM"] + o["widthM"])
                ua, ub = sorted((u_of(*a), u_of(*b)))
                zb = ffl + o["sillM"]
                zt = zb + o["heightM"]
                rect = box(ua, zb, ub, zt)
                if visible[d].intersection(rect).area < rect.area * 0.95:
                    continue
                _elev_opening(view, o, ua, ub, zb, zt)
        # ground line, datums and overall height
        u_all = [c for d in depths for c in (merged[d].bounds[0], merged[d].bounds[2])]
        u0, u1 = min(u_all), max(u_all)
        view.add(Line((u0 - 2.0, 0.0), (u1 + 2.0, 0.0), "A-GRND", weight=0.7))
        top_z = max(p.bounds[3] for _, p, *_ in faces)
        _datums(view, u0, levels, top_z)
        _vdim(view, u1 + 6 * view.mm, 0.0, top_z, "A-ANNO-DIMS")
        out.append(view)
    return out


def _clip_h(view: View, geom, z: float, layer: str, weight: float) -> None:
    from shapely.geometry import LineString

    if geom.is_empty:
        return
    x0, _, x1, _ = geom.bounds
    seg = LineString([(x0 - 1, z), (x1 + 1, z)]).intersection(geom)
    for part in getattr(seg, "geoms", [seg]):
        if part.geom_type == "LineString" and part.length > 1e-3:
            view.add(Line(part.coords[0], part.coords[-1], layer, weight=weight))


def _articulation(view: View, faces, visible, levels, tops, parapet) -> None:
    """Lines that come from the geometry: plinth at ground FFL, slab bands at upper FFLs, parapet coping."""
    from shapely.ops import unary_union

    allvis = unary_union([v.buffer(0) for v in visible.values()])
    ground = min(levels, key=lambda l: l["level"])
    _clip_h(view, allvis, ground["finishedFloorLevelM"], "A-ELEV", 0.25)  # plinth line
    for l in levels:
        if l["level"] > 0:
            _clip_h(view, allvis, l["finishedFloorLevelM"], "A-ELEV-FIN", 0.18)
            _clip_h(view, allvis, l["finishedFloorLevelM"] - SLAB_M, "A-ELEV-FIN", 0.13)
    for d, poly, lvl, _w in faces:
        top = poly.bounds[3]
        if abs(top - tops[lvl][1]) > 1e-6:  # this face carries a parapet above its roof slab
            vis = visible[d].intersection(poly)
            _clip_h(view, vis, top - 0.075, "A-ELEV-FIN", 0.18)  # coping
            _clip_h(view, vis, tops[lvl][1], "A-ELEV-FIN", 0.13)  # roof slab level behind the parapet


def _front_direction(doc) -> str | None:
    site = doc.get("site")
    if not site:
        return None
    ring = [(p["x"], p["y"]) for p in site["parcel"]]
    from shapely.geometry import Point, Polygon

    parcel = Polygon(ring)
    for e in site["edges"]:
        if e["role"] != "FRONT":
            continue
        a, b = ring[e["index"]], ring[(e["index"] + 1) % len(ring)]
        nx, ny = (b[1] - a[1]), -(b[0] - a[0])
        mid = ((a[0] + b[0]) / 2, (a[1] + b[1]) / 2)
        if parcel.contains(Point(mid[0] + nx * 1e-3, mid[1] + ny * 1e-3)):
            nx, ny = -nx, -ny
        if abs(nx) >= abs(ny):
            return "E" if nx > 0 else "W"
        return "N" if ny > 0 else "S"
    return None


def _elev_opening(view: View, o, ua, ub, zb, zt):
    fr = 0.05
    view.add(Poly(((ua, zb), (ub, zb), (ub, zt), (ua, zt)), "A-ELEV", fill="white", weight=0.25))
    view.add(Poly(((ua + fr, zb + (fr if o["kind"] == "window" else 0)), (ub - fr, zb + (fr if o["kind"] == "window" else 0)),
                   (ub - fr, zt - fr), (ua + fr, zt - fr)), "A-ELEV-FIN", fill=None, weight=0.13))
    if o["kind"] == "window":
        if ub - ua > 1.2:
            mu = (ua + ub) / 2
            view.add(Line((mu, zb + fr), (mu, zt - fr), "A-ELEV-FIN", weight=0.18))
        view.add(Line((ua - 0.05, zb - 0.03), (ub + 0.05, zb - 0.03), "A-ELEV", weight=0.35))  # sill
    else:
        view.add(Line((ua + fr, zt - fr), ((ua + ub) / 2, zb), "A-ELEV-FIN", dash="hidden"))  # leaf hinge indication
        view.add(Line((ub - fr, zt - fr), ((ua + ub) / 2, zb), "A-ELEV-FIN", dash="hidden"))
    view.add(Text(((ua + ub) / 2, zt + 2.2 * view.mm), o["typeMark"], SMALL, "A-ANNO-SYMB"))


def _datums(view: View, u0, levels, top_z):
    m = view.mm
    x = u0 - 4 * m
    rows = [(0.0, "GROUND (assumed datum)")]
    rows += [(l["finishedFloorLevelM"], f"FFL {l['name'].upper()}") for l in levels]
    rows += [(top_z, "TOP OF PARAPET")]
    last = None
    for z, name in rows:
        view.add(Line((x - 4 * m, z), (x, z), "A-ANNO-SYMB", weight=0.13))
        view.add(Poly(((x - 2 * m, z), (x - 0.8 * m, z + 1.4 * m), (x - 3.2 * m, z + 1.4 * m)), "A-ANNO-SYMB", fill="poche"))
        ty = z if last is None or z - last >= SMALL * 1.3 * m else last + SMALL * 1.3 * m
        view.add(Text((x - 4.5 * m, ty), f"{level_text(z)}  {name}", SMALL, "A-ANNO-TEXT", "end", "middle"))
        if abs(ty - z) > 1e-9:
            view.add(Line((x - 4.5 * m, ty), (x - 4 * m, z), "A-ANNO-SYMB", weight=0.09))
        last = ty


def _vdim(view: View, u, z0, z1, layer):
    m = view.mm
    view.add(Line((u, z0), (u, z1), layer))
    for z in (z0, z1):
        view.add(Line((u - 2 * m, z), (u + 1.5 * m, z), layer))
        view.add(Line((u - 1.2 * m, z - 1.2 * m), (u + 1.2 * m, z + 1.2 * m), layer, weight=0.35))
    view.add(Text((u + 2.2 * m, (z0 + z1) / 2), mm_text(z1 - z0), SMALL, layer, "middle", "base", rotation=90.0))


# ------------------------------------------------------------------------------------------------ sections
def _section_opening(view: View, o, ua, ub, z_sill, z_head) -> None:
    """Opening cut by a section: head and sill lines across the wall; a window also shows its glazing at mid-thickness.

    A door has no sill (its threshold is the floor) so only the head is drawn."""
    view.add(Line((ua, z_head), (ub, z_head), "A-GLAZ", weight=0.35))
    if o["kind"] == "window":
        view.add(Line((ua, z_sill), (ub, z_sill), "A-GLAZ", weight=0.35))
        view.add(Line(((ua + ub) / 2, z_sill), ((ua + ub) / 2, z_head), "A-GLAZ", weight=0.18))


def section_views(doc: dict, scale: int) -> list[View]:
    from shapely.geometry import LineString, Polygon, box
    from shapely.ops import unary_union

    levels, tops, parapet = _heights(doc)
    out = []
    for cut in doc.get("sectionCuts", []):
        letter = cut["id"]
        view = View(f"section-{letter}", f"Section {letter}", "SECTION", scale)
        labels = Labels(view)
        if cut["axis"] == "X":
            line_of = lambda bx: LineString([(bx[0] - 1, cut["atM"]), (bx[2] + 1, cut["atM"])])  # noqa: E731
            u_of = lambda x, y: x  # noqa: E731
        else:
            line_of = lambda bx: LineString([(cut["atM"], bx[1] - 1), (cut["atM"], bx[3] + 1)])  # noqa: E731
            u_of = lambda x, y: -y  # noqa: E731
        spans_all = []
        for f in sorted(doc["floors"], key=lambda f: f["level"]):
            z0, z1 = tops[f["level"]]
            top_floor = f["level"] == max(tops)
            outline = floor_outline(f)
            cl = line_of(outline.bounds)
            # cut walls (solid poché)
            for w in f["walls"]:
                body = LineString(wall_line(w)).buffer(w["thicknessM"] / 2, cap_style="square")
                seg = cl.intersection(body)
                if seg.is_empty or seg.length < 1e-6 or seg.geom_type != "LineString":
                    continue
                ua, ub = sorted(u_of(*c) for c in (seg.coords[0], seg.coords[-1]))
                zb = 0.0 if f["level"] == 0 else z0
                zt = z1 - SLAB_M + (SLAB_M + parapet if top_floor and w["kind"] == "EXTERIOR" else 0.0)
                # openings cut by the section
                gaps = []
                for o in f["openings"]:
                    if o["wallId"] != w["id"]:
                        continue
                    a, b = along(w, o["offsetM"]), along(w, o["offsetM"] + o["widthM"])
                    if LineString([a, b]).buffer(w["thicknessM"]).intersects(cl):
                        gaps.append(box(ua - 0.01, z0 + o["sillM"], ub + 0.01, z0 + o["sillM"] + o["heightM"]))
                        _section_opening(view, o, ua, ub, z0 + o["sillM"], z0 + o["sillM"] + o["heightM"])
                solid = box(ua, zb, ub, zt).difference(unary_union(gaps)) if gaps else box(ua, zb, ub, zt)
                for ring in _rings(solid):
                    view.add(Poly(ring, "A-SECT", fill="poche", weight=0.5))
            # slab at this level and roof slab (hatched), minus stair openings
            spans = cl.intersection(outline.buffer(max((w["thicknessM"] for w in f["walls"]), default=0.23) / 2, join_style="mitre"))
            voids = unary_union([Polygon(_pts(v["polygon"])) for v in doc.get("voids", []) if v["level"] == f["level"] and v["kind"] == "STAIR_OPENING"]) \
                if doc.get("voids") else None
            for part in getattr(spans, "geoms", [spans]):
                if part.is_empty or part.length < 1e-6:
                    continue
                if voids is not None and not voids.is_empty:
                    part = part.difference(voids)
                for p2 in getattr(part, "geoms", [part]):
                    if p2.is_empty or p2.length < 1e-6:
                        continue
                    ua, ub = sorted(u_of(*c) for c in (p2.coords[0], p2.coords[-1]))
                    spans_all.append((ua, ub))
                    slab_bottom = z0 - SLAB_M
                    slab = box(ua, slab_bottom, ub, z0)
                    view.add(Poly(tuple(slab.exterior.coords)[:-1], "A-SECT", fill="poche-light", weight=0.35))
                    for a, b in _hatch(slab, 0.12, 45):
                        view.add(Line(a, b, "A-SECT-PATT"))
                    if top_floor:
                        roof = box(ua, z1 - SLAB_M, ub, z1)
                        view.add(Poly(tuple(roof.exterior.coords)[:-1], "A-SECT", fill="poche-light", weight=0.35))
                        for a, b in _hatch(roof, 0.12, 45):
                            view.add(Line(a, b, "A-SECT-PATT"))
            # room names along the cut
            for s in f["spaces"]:
                hit = cl.intersection(Polygon(_pts(s["polygon"])))
                for seg in getattr(hit, "geoms", [hit]):
                    if seg.is_empty or seg.geom_type != "LineString" or seg.length < 0.8:
                        continue
                    ua, ub = sorted(u_of(*c) for c in (seg.coords[0], seg.coords[-1]))
                    labels.place([((ua + ub) / 2, z0 + 1.4)], [(s["name"].upper(), False)], sizes=(SMALL,))
        # stairs crossed by the cut: profile of flights
        for st in doc.get("stairs", []):
            for fl in st["flights"]:
                pts = [(u_of(l[0]["x"], l[0]["y"]) * 0.5 + u_of(l[1]["x"], l[1]["y"]) * 0.5) for l in fl["treadLines"]]
                cl_pts = [LineString([(l[0]["x"], l[0]["y"]), (l[1]["x"], l[1]["y"])]).intersects(
                    line_of(floor_outline(doc["floors"][0]).bounds)) for l in fl["treadLines"]]
                if not any(cl_pts):
                    continue
                base = tops[st["fromLevel"]][0] + fl["baseHeightM"]
                _stair_profile(view, pts, base, st["riserHeightM"], cut=True)
        if not spans_all:
            continue
        u0 = min(a for a, _ in spans_all)
        u1 = max(b for _, b in spans_all)
        view.add(Line((u0 - 2.0, 0.0), (u1 + 2.0, 0.0), "A-GRND", weight=0.7))
        top_z = max(t[1] for t in tops.values()) + parapet
        _datums(view, u0, levels, top_z)
        _vdim(view, u1 + 6 * view.mm, 0.0, top_z, "A-ANNO-DIMS")
        view.add(Text(((u0 + u1) / 2, -4 * view.mm), "Foundations and structure not designed (concept section).", SMALL, "A-ANNO-TEXT"))
        out.append(view)
    return out


def _stair_profile(view: View, us, base, r, cut=True):
    """Sawtooth stair profile from nosing positions (u) rising from `base` by riser `r`."""
    if not us:
        return
    pts = []
    z = base
    for i, u in enumerate(us):
        pts.append((u, z))
        z += r
        pts.append((u, z))
        if i + 1 < len(us):
            pts.append((us[i + 1], z))
    view.add(Poly(tuple(pts), "A-SECT" if cut else "A-STRS", closed=False, weight=0.5 if cut else 0.18))
    # waist line under the flight (indicative)
    view.add(Line((us[0], base - 0.15), (us[-1], z - 0.15 - r), "A-SECT" if cut else "A-STRS", weight=0.25))


def stair_detail_views(doc: dict, scale: int) -> list[View]:
    """Staircase section along each flight (the stair's own geometry, levels, riser/going, headroom)."""
    out = []
    levels, tops, _ = _heights(doc)
    for st in doc.get("stairs", []):
        view = View(f"stair-{st['id']}", f"Staircase section ({st['type'].replace('_', '-').lower()})", "STAIR", scale)
        z_base = tops[st["fromLevel"]][0]
        u = 0.0
        prev_end = None
        for i, fl in enumerate(st["flights"]):
            n = fl["risers"]
            us = [u + k * st["goingM"] for k in range(n)]
            _stair_profile(view, us, z_base + fl["baseHeightM"], st["riserHeightM"], cut=i == 0)
            u = us[-1] + st["goingM"] + (st["widthM"] if st["landings"] else 0.0)
            if st["landings"] and i < len(st["landings"]):
                lz = z_base + st["landings"][i]["heightM"]
                view.add(Poly(((us[-1], lz - 0.15), (u, lz - 0.15), (u, lz), (us[-1], lz)), "A-SECT", fill="poche-light"))
            prev_end = us[-1]
        z_top = z_base + st["floorToFloorM"]
        span = (-1.0, u + 1.0)
        for z, name in ((z_base, "LOWER FFL"), (z_top, "UPPER FFL")):
            view.add(Poly(((span[0], z - 0.15), (span[1], z - 0.15), (span[1], z), (span[0], z)), "A-SECT", fill="poche-light", weight=0.35))
            view.add(Text((span[0], z + 1.5 * view.mm), f"{level_text(z)} {name}", SMALL, "A-ANNO-TEXT", "start", "base"))
        _vdim(view, span[1] + 5 * view.mm, z_base, z_top, "A-ANNO-DIMS")
        view.add(Text(((span[0] + span[1]) / 2, z_base - 6 * view.mm),
                      f"{st['riserCount']} risers @ {st['riserHeightM'] * 1000:.0f} mm · going {st['goingM'] * 1000:.0f} mm · "
                      f"width {st['widthM'] * 1000:.0f} mm" + (f" · headroom {st['headroomM'] * 1000:.0f} mm" if st.get("headroomM") else ""),
                      SMALL, "A-ANNO-TEXT"))
        view.add(Text(((span[0] + span[1]) / 2, z_base - 10 * view.mm),
                      "Design defaults, not legal minimums — statutory stair dimensions require professional review.",
                      SMALL, "A-ANNO-TEXT"))
        del prev_end
        out.append(view)
    return out


# ------------------------------------------------------------------------------------------------ roof plan
def roof_view(doc: dict, scale: int) -> View:
    from shapely.geometry import Polygon

    view = View("roof", "Roof plan", "ROOF", scale)
    labels = Labels(view)
    floors = sorted(doc["floors"], key=lambda f: f["level"])
    faces = {f["level"]: outer_face(f) for f in floors}
    covered = None
    for f in reversed(floors):
        face = faces[f["level"]]
        roof = face if covered is None else face.difference(covered)
        for part in getattr(roof, "geoms", [roof]):
            if part.geom_type != "Polygon" or part.area < 0.5:
                continue
            view.add(Poly(tuple(part.exterior.coords)[:-1], "A-ROOF", fill="white", weight=0.5))
            inner = part.buffer(-0.23, join_style="mitre")
            for ring in _rings(inner):
                view.add(Poly(ring, "A-ROOF", fill=None, weight=0.18))
            for hole in part.interiors:
                view.add(Poly(tuple(hole.coords)[:-1], "A-SITE-COUR", fill="court", weight=0.35))
            c = inner.representative_point() if not inner.is_empty else part.representative_point()
            lvl = next(l for l in doc["levels"] if l["level"] == f["level"])
            top = lvl["finishedFloorLevelM"] + lvl["floorToFloorM"]
            labels.place([(c.x, c.y)], [("FLAT ROOF (CONCEPT)", True), (f"TOP OF SLAB {level_text(top)}", False),
                                        (f"PARAPET {doc['roof']['parapetM'] * 1000:.0f}", False)])
            # indicative fall arrow towards the nearest outer edge (assumption)
            x0, y0, x1, y1 = part.bounds
            a = (c.x, c.y - 0.3 * (y1 - y0) * 0.5)
            b = (c.x, max(y0 + 0.6, a[1] - 1.5))
            if b[1] < a[1]:
                _arrow(view, a, b, "A-ROOF")
                labels.place([(c.x + 1.2, (a[1] + b[1]) / 2)], [("FALL (ASSUMED)", False)], sizes=(SMALL,))
            corners = sorted(set(inner.exterior.coords) if inner.geom_type == "Polygon" else [], key=lambda q: (q[1], q[0]))[:2]
            for q in corners:
                view.add(Circle((q[0] + 0.25, q[1] + 0.25), 1.4, "A-ROOF"))
                labels.place([(q[0] + 0.25, q[1] + 0.25 + 3.5 * view.mm)], [("RWO (assumed position)", False)], sizes=(SMALL * 0.9,))
        covered = face if covered is None else covered.union(face)
    for v in doc.get("voids", []):
        if v["kind"] == "COURTYARD" and v["level"] == floors[0]["level"]:
            c = Polygon(_pts(v["polygon"])).representative_point()
            labels.place([(c.x, c.y)], [("COURTYARD — OPEN TO SKY", False)], sizes=(SMALL,))
    for f in floors[1:]:
        for s in f["spaces"]:
            if s["type"] == "balcony":
                p = Polygon(_pts(s["polygon"]))
                for a, b in _hatch(p, 0.3, 45):
                    view.add(Line(a, b, "A-ROOF", weight=0.09))
    top_stairs = [st for st in doc.get("stairs", []) if st["toLevel"] == floors[-1]["level"]]
    note = "Roof access: not provided by this concept (maintenance access to be designed)." if not any(
        st["toLevel"] > floors[-1]["level"] for st in doc.get("stairs", [])) else "Roof access via staircase."
    x0, y0, x1, y1 = view.bounds()
    view.add(Text(((x0 + x1) / 2, y0 - 6 * view.mm), note, SMALL, "A-ANNO-TEXT"))
    view.add(Text(((x0 + x1) / 2, y0 - 10 * view.mm),
                  "Drainage: falls and outlets are assumptions; drainage performance is not engineered.", SMALL, "A-ANNO-TEXT"))
    del top_stairs
    return view
