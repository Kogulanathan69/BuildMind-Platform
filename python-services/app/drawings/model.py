"""Unified architectural drawing representation (Work Package 06).

Every drawing (site plan, floor plans, elevations, sections, stair detail, roof plan, schedules) is built ONCE from
the authoritative bm-geometry document into these primitives; the SVG, DXF and PDF writers only serialize them.
That is what makes the three formats geometrically identical: there is no second drawing path.

Coordinates of a View are model metres (x right, y up). Annotation sizes (text height, line weight, dash lengths,
dimension offsets) are PAPER millimetres; a View carries its scale denominator, so the writers convert paper sizes
to model units consistently (DXF text height = size_mm × scale in model millimetres). Tables are Views in paper
millimetres with ``paper=True``.
"""
from __future__ import annotations

from dataclasses import dataclass, field

Pt2 = tuple[float, float]

# CAD layers (AIA-style names) with pen weight (mm) and colour (ACI) used by all writers.
LAYERS: dict[str, tuple[float, int]] = {
    "A-WALL": (0.50, 7), "A-WALL-PATT": (0.0, 8), "A-DOOR": (0.25, 4), "A-GLAZ": (0.25, 5), "A-FURN": (0.13, 8),
    "A-FIXT": (0.18, 3), "A-STRS": (0.25, 6), "A-STRS-ABOVE": (0.18, 6), "A-VOID": (0.18, 1), "A-AREA-IDEN": (0.18, 7),
    "A-ANNO-DIMS": (0.18, 2), "A-ANNO-TEXT": (0.18, 7), "A-ANNO-SYMB": (0.25, 7), "A-ANNO-TTLB": (0.35, 7),
    "A-ANNO-SCHD": (0.18, 7), "A-SECT": (0.50, 7), "A-SECT-PATT": (0.13, 8), "A-ELEV": (0.35, 7),
    "A-ELEV-OTLN": (0.50, 7), "A-ELEV-FIN": (0.18, 8), "A-ROOF": (0.35, 7), "A-SITE-BNDY": (0.50, 1),
    "A-SITE-ENVL": (0.25, 3), "A-SITE-BLDG": (0.50, 7), "A-SITE-PARK": (0.25, 30), "A-SITE-ROAD": (0.25, 8),
    "A-SITE-COUR": (0.13, 3), "A-GRND": (0.70, 7),
}
DASHES = {"dashed": (3.0, 1.5), "hidden": (1.5, 1.0), "center": (6.0, 1.5, 1.0, 1.5), "border": (6.0, 1.5, 1.0, 1.5, 1.0, 1.5)}
FILLS = {"poche": 0.25, "poche-light": 0.55, "site-building": 0.82, "court": 0.93, "white": 1.0, "road": 0.88}


@dataclass(frozen=True)
class Line:
    a: Pt2
    b: Pt2
    layer: str
    weight: float | None = None  # paper mm; None = layer default
    dash: str | None = None


@dataclass(frozen=True)
class Poly:
    pts: tuple[Pt2, ...]
    layer: str
    closed: bool = True
    fill: str | None = None
    weight: float | None = None
    dash: str | None = None
    stroke: bool = True


@dataclass(frozen=True)
class Arc:
    centre: Pt2
    radius: float
    start_deg: float
    end_deg: float  # counter-clockwise from start
    layer: str
    weight: float | None = None


@dataclass(frozen=True)
class Circle:
    centre: Pt2
    radius_mm: float  # paper size (symbols)
    layer: str
    fill: str | None = None


@dataclass(frozen=True)
class Text:
    pos: Pt2
    text: str
    size_mm: float
    layer: str = "A-ANNO-TEXT"
    anchor: str = "middle"  # start | middle | end
    valign: str = "middle"  # base | middle | top
    rotation: float = 0.0  # degrees counter-clockwise
    bold: bool = False


Item = Line | Poly | Arc | Circle | Text


@dataclass
class View:
    key: str
    title: str
    kind: str  # SITE | PLAN | ELEVATION | SECTION | STAIR | ROOF | TABLE | NOTES
    scale: int  # denominator (1 for paper-space tables)
    items: list[Item] = field(default_factory=list)
    subtitle: str = ""
    paper: bool = False
    level: int | None = None
    # (header, rows, text size) for paper tables, so a long schedule can continue in another free rectangle
    table: tuple | None = None

    def add(self, *items: Item) -> None:
        self.items.extend(items)

    @property
    def mm(self) -> float:
        """Model metres per paper millimetre (paper views: 1 mm per mm)."""
        return 1.0 if self.paper else self.scale / 1000.0

    def bounds(self) -> tuple[float, float, float, float]:
        from app.drawings.text import width

        xs: list[float] = []
        ys: list[float] = []
        for it in self.items:
            if isinstance(it, Line):
                xs += [it.a[0], it.b[0]]
                ys += [it.a[1], it.b[1]]
            elif isinstance(it, Poly):
                xs += [p[0] for p in it.pts]
                ys += [p[1] for p in it.pts]
            elif isinstance(it, Arc):
                xs += [it.centre[0] - it.radius, it.centre[0] + it.radius]
                ys += [it.centre[1] - it.radius, it.centre[1] + it.radius]
            elif isinstance(it, Circle):
                r = it.radius_mm * self.mm
                xs += [it.centre[0] - r, it.centre[0] + r]
                ys += [it.centre[1] - r, it.centre[1] + r]
            elif isinstance(it, Text):
                w = width(it.text, it.size_mm, it.bold) * self.mm
                h = it.size_mm * self.mm
                if abs(it.rotation) > 1e-9:
                    xs += [it.pos[0] - h, it.pos[0] + h]
                    ys += [it.pos[1] - w, it.pos[1] + w]
                else:
                    x0 = it.pos[0] - (w if it.anchor == "end" else w / 2 if it.anchor == "middle" else 0)
                    xs += [x0, x0 + w]
                    ys += [it.pos[1] - h, it.pos[1] + h]
        if not xs:
            return 0.0, 0.0, 0.0, 0.0
        return min(xs), min(ys), max(xs), max(ys)


@dataclass
class Placed:
    view: View
    x_mm: float  # paper position of the view's model min corner
    y_mm: float
    origin: Pt2  # model point mapped to (x_mm, y_mm)


@dataclass
class Sheet:
    number: str
    title: str
    size: str  # A1 | A3
    width_mm: float
    height_mm: float
    views: list[Placed] = field(default_factory=list)
    items: list[Item] = field(default_factory=list)  # paper-space items (border, title block), mm, y up


@dataclass
class DrawingSet:
    project: dict
    sheets: list[Sheet]
    views: list[View]
    geometry_hash: str
    revision: int
    plan_id: str
