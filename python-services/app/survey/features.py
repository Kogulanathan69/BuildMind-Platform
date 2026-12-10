"""Boundary features written or drawn on a survey plan: roads, lanes, gates, walls, fences, neighbours, street lines.

Everything here is a candidate read from the plan itself. Nothing is inferred beyond what the page shows:

* A feature is text the plan prints (a word, a label rebuilt from turned lettering, a symbol letter the plan's own
  legend defines) or a line style the legend defines (a dashed coloured line). A keyword alone does not make a drawing:
  a wall mark counts as drawn only when it sits on a line of the drawing, and the plan's legend must define the letter.
* A road, a lane or a gate is shown as written. It never establishes legal access, ownership or a setback.
* A feature is attached to a side of the lot only when it lies clearly closest to that one side. An ambiguous or distant
  feature keeps its place on the page and no side; it is never guessed onto one.
* Owner labels are text printed beside the lot. They are not verified ownership.

The plan's page position is kept for every feature so the customer can see where it came from.
"""
import re
from dataclasses import dataclass
from math import atan2, degrees, hypot

MAX_FEATURES = 160
TOUCH_PT = 3.0                  # fragments of one turned word touch or nearly touch
MAX_FRAGMENT_ASPECT = 2.4       # a piece of turned lettering is not a long horizontal word
MIN_TURN_DEG = 12.0             # a chain flatter than this is ordinary horizontal text
LABEL_REACH_PT = 40.0           # a label is attached to a side only within this reach
SYMBOL_REACH_PT = 25.0          # a legend symbol letter lies right beside its line
AMBIGUITY_RATIO = 1.5
AMBIGUITY_MARGIN_PT = 4.0
ROAD_REACH_PT = 60.0            # a road is lettered in its own width, so it can lie farther from the lot
SAMPLE_MARGIN_PT = 45.0         # the legend draws a sample of each line to the left of its text
NEAR_LOT_PT = 160.0             # plan text farther than this from the lot (titles, tables) is not a boundary feature
ON_LINE_PT = 7.0
_BLACK = "rgb(0%, 0%, 0%)"
STREET_LINE_REACH_PT = 60.0
MAX_PARALLEL_DEG = 8.0

KINDS = ("ROAD", "LANE", "PATH", "GATE", "WALL", "FENCE", "BOUNDARY_MARK", "NEIGHBOUR", "STREET_LINE", "RESERVATION",
         "UNKNOWN")

_FLAGS = re.IGNORECASE
_ROAD = re.compile(r"^(?:[A-Za-z.'-]{2,30}\s?)?(?:road|street|highway|mawatha|veethy)(?:\s?\(\s?[A-Z.]{2,8}\s?\))?$", _FLAGS)
_ROAD_WORD = re.compile(r"^(?:road|mawatha|veethy)(?:\s?\(\s?[A-Z.]{2,8}\s?\))?$", _FLAGS)
_LANE = re.compile(r"^(?:[A-Za-z.'-]{2,30}\s)?(?:lane|access\s+(?:road|way)|right\s+of\s+way)$", _FLAGS)
_PATH = re.compile(r"^(?:[A-Za-z.'-]{2,30}\s)?(?:(?:foot|common)\s?)?path(?:way)?$|^(?:foot|cart)\s?track$", _FLAGS)
_BOUNDARY_MARK = re.compile(r"^(?:boundary\s+(?:stone|mark|post|peg)s?)$", _FLAGS)
# A width written inside the label itself, "Path(6ft": the name ends where the bracketed figure starts.
_BRACKETED_WIDTH = re.compile(r"\s*\(\s*\d.*$")
_GATE = re.compile(r"^(?:main\s+)?gates?$", _FLAGS)
_WALL = re.compile(r"^(?:boundary\s+|compound\s+|masonry\s+|brick\s+)?wall$", _FLAGS)
_FENCE = re.compile(r"^(?:wire\s+|barbed\s+wire\s+|chain\s*link\s+)?fenc(?:e|es|ing)$", _FLAGS)
_RESERVATION = re.compile(r"^(?:road\s+)?reserv(?:ation|e)$", _FLAGS)
_LEGEND_ROW = re.compile(r"^(?P<sym>[A-Za-z]{1,3}|Road\s?\(\s?[A-Z.]{2,8}\s?\))\s*:\s*(?P<meaning>[A-Za-z].{1,80})$")
_LEGEND_HEAD = re.compile(r"^(?:reference|legend|key|notes?)\b", _FLAGS)
_STREET_LINE = re.compile(r"street\s+line|building\s+line|road\s+reserv", _FLAGS)
_WIDTH = re.compile(r"(\d{1,3}(?:\.\d{1,2})?)\s*(feet|foot|ft|metres|meters|metre|meter|m)\b", _FLAGS)
_NAME = re.compile(r"^[A-Z][a-z]{3,}$")
_NOT_NAMES = frozenset((
    "lot", "latrine", "well", "pit", "gate", "lane", "road", "from", "to", "plan", "scale", "village", "district",
    "province", "division", "reference", "masonry", "wall", "undefined", "permanent", "building", "street", "line",
    "feet", "development", "authority", "sheet", "north", "south", "east", "west", "extent", "total", "remarks",
    "lachchams", "kulies", "metres", "situated", "grama", "niladhari", "bearing", "assessment", "ward", "within",
    "municipal", "council", "limits", "bounded", "above", "containing", "land", "called", "parcels", "other",
    "part", "plan", "deed", "notary", "public", "attorney", "attested", "corpus", "surveyed", "covered", "house",
    "houses", "garden", "tank", "well", "temple", "church", "school", "drain", "canal", "river", "path", "track",
))
_MEANING_KIND = (
    (re.compile(r"\b(?:masonry|boundary|compound|brick|stone)?\s*wall\b", _FLAGS), "WALL"),
    (re.compile(r"\b(?:wire\s+)?fenc", _FLAGS), "FENCE"),
    (re.compile(r"\bundefined\b|\bunknown\b|\bno\s+boundary\b", _FLAGS), "UNKNOWN"),
    (re.compile(r"\bboundary\s+(?:stone|mark|post|peg)s?\b|\bpegs?\b|\bstones?\b", _FLAGS), "BOUNDARY_MARK"),
    (re.compile(r"\bgate\b", _FLAGS), "GATE"),
    (re.compile(r"\b(?:foot\s?)?path\b", _FLAGS), "PATH"),
    (re.compile(r"\bstreet\s+line\b|\bbuilding\s+line\b", _FLAGS), "STREET_LINE"),
    (re.compile(r"\broad\b", _FLAGS), "ROAD"),
)

LEGEND_WARNING = "Defined by the plan's own legend. It describes the line or mark, not who owns or may use it."
NO_ACCESS = "Written on the plan. This does not show legal access, ownership or a right of way."


@dataclass(frozen=True)
class Piece:
    text: str
    x0: float
    y0: float
    x1: float
    y1: float
    turned: bool = False
    angle: float | None = None

    @property
    def cx(self) -> float:
        return (self.x0 + self.x1) / 2

    @property
    def cy(self) -> float:
        return (self.y0 + self.y1) / 2


def _gap(a, b) -> float:
    dx = max(0.0, max(a.x0, b.x0) - min(a.x1, b.x1))
    dy = max(0.0, max(a.y0, b.y0) - min(a.y1, b.y1))
    return hypot(dx, dy)


def _aspect(w) -> float:
    return (w.x1 - w.x0) / max(w.y1 - w.y0, 0.1)


def pieces_of(layout) -> list[Piece]:
    """Every word of the page, with turned lettering rebuilt.

    Poppler breaks lettering that is turned (not level, not square-on) into short pieces that each sit in a line of
    their own, e.g. "Roa", "d", "(RD", "A)". Pieces that touch one another along a slanted run are joined, in reading
    order (left to right), into one piece whose box covers the run. Level text is never joined here.
    """
    words = [w for line in layout.lines for w in line.words if w.text.strip()]
    small = [i for i, w in enumerate(words)
             if _aspect(w) <= MAX_FRAGMENT_ASPECT and not (len(w.text) == 1 and w.text.isupper())]
    parent = {i: i for i in small}

    def find(i):
        while parent[i] != i:
            parent[i] = parent[parent[i]]
            i = parent[i]
        return i

    for n, i in enumerate(small):
        for j in small[n + 1:]:
            a, b = words[i], words[j]
            if _gap(a, b) > TOUCH_PT:
                continue
            dx, dy = abs(a.cx - b.cx), abs(a.cy - b.cy)
            if dx + dy == 0 or degrees(atan2(dy, dx)) < MIN_TURN_DEG:
                continue
            parent[find(i)] = find(j)
    groups: dict[int, list[int]] = {}
    for i in small:
        groups.setdefault(find(i), []).append(i)
    merged = set()
    out: list[Piece] = []
    for members in groups.values():
        if len(members) < 2:
            continue
        run = sorted((words[i] for i in members), key=lambda w: (w.cx, -w.cy))
        xs, ys = [w.cx for w in run], [w.cy for w in run]
        angle = degrees(atan2(ys[-1] - ys[0], xs[-1] - xs[0])) if xs[-1] != xs[0] else -90.0
        out.append(Piece("".join(w.text for w in run), min(w.x0 for w in run), min(w.y0 for w in run),
                         max(w.x1 for w in run), max(w.y1 for w in run), True, round(angle, 1)))
        merged.update(members)
    out += [Piece(w.text, w.x0, w.y0, w.x1, w.y1) for i, w in enumerate(words) if i not in merged]
    return out


@dataclass(frozen=True)
class LegendEntry:
    symbol: str
    meaning: str
    kind: str | None
    box: tuple[float, float, float, float]


def _flat(text: str) -> str:
    return re.sub(r"\s+", " ", text.replace("\t", " ")).strip()


def legend_of(layout) -> tuple[list[LegendEntry], tuple[float, float, float, float] | None]:
    """The plan's own key: "W : Masonry Wall". Returns its entries and the box the whole key occupies.

    A row is read from its colon, so a mark of the drawing that happens to sit at the same height ("U", "Ja") is never
    taken for part of the key.
    """
    entries: list[LegendEntry] = []
    boxes = []
    heading = False
    for line in layout.lines:
        words = list(line.words)
        if any(_LEGEND_HEAD.match(w.text) for w in words):
            heading = True
            head = next(w for w in words if _LEGEND_HEAD.match(w.text))
            boxes.append((head.x0, head.y0, head.x1, head.y1))
        for i, colon in enumerate(words):
            if colon.text != ":":
                continue
            meaning_words = []
            for w in words[i + 1:]:
                if meaning_words and w.x0 - meaning_words[-1].x1 > 40:
                    break
                meaning_words.append(w)
            if not meaning_words:
                continue
            symbol = ""
            if i > 0 and colon.x0 - words[i - 1].x1 <= 25:
                symbol = words[i - 1].text
                if i > 1 and re.fullmatch(r"\(\s?[A-Z.]{2,8}\s?\)", symbol) and words[i - 2].text.lower() == "road":
                    symbol = f"Road {symbol}"
            meaning = _flat(" ".join(w.text for w in meaning_words))
            if not re.match(r"[A-Za-z]", meaning):
                continue
            is_symbol = re.fullmatch(r"[A-Za-z]{1,3}|Road \(\s?[A-Z.]{2,8}\s?\)", symbol) is not None
            street = _STREET_LINE.search(meaning) is not None
            if not (is_symbol or street):
                continue
            first = words[i - 1] if symbol else colon
            box = (min(first.x0, colon.x0), min(w.y0 for w in meaning_words + [colon]),
                   max(w.x1 for w in meaning_words), max(w.y1 for w in meaning_words + [colon]))
            boxes.append(box)
            kind = next((k for pattern, k in _MEANING_KIND if pattern.search(meaning)), None)
            entries.append(LegendEntry(symbol if is_symbol else "", meaning, kind, box))
    if not entries or (not heading and len(entries) < 2):
        return [], None
    cx = sorted(b[0] for b in boxes)[len(boxes) // 2]
    cy = sorted(b[1] for b in boxes)[len(boxes) // 2]
    near = [b for b in boxes if abs(b[0] - cx) < 220 and abs(b[1] - cy) < 130]
    box = (min(b[0] for b in near) - 4, min(b[1] for b in near) - 4,
           max(b[2] for b in near) + 4, max(b[3] for b in near) + 4)
    return [e for e in entries if box[0] <= e.box[0] and e.box[2] <= box[2]], box


def _inside(p: Piece, box) -> bool:
    return box is not None and box[0] <= p.cx <= box[2] and box[1] <= p.cy <= box[3]


# ---------------------------------------------------------------- the lot and its sides

def _side_of(point, corners, reach: float):
    """(side index, position along it 0..1, distance) when the point is clearly closest to exactly one side."""
    best = []
    for i, a in enumerate(corners):
        b = corners[(i + 1) % len(corners)]
        dx, dy = b[0] - a[0], b[1] - a[1]
        length2 = dx * dx + dy * dy
        t = 0.0 if length2 == 0 else max(0.0, min(1.0, ((point[0] - a[0]) * dx + (point[1] - a[1]) * dy) / length2))
        best.append((hypot(point[0] - (a[0] + t * dx), point[1] - (a[1] + t * dy)), i, t))
    best.sort()
    (d1, i1, t1), (d2, _, _) = best[0], best[1]
    if d1 > reach or d2 < d1 * AMBIGUITY_RATIO + AMBIGUITY_MARGIN_PT:
        return None
    return i1, round(t1, 3), round(d1, 1)


def _side_of_box(box, corners, reach: float):
    """Like _side_of for a block of text: the block is as close to a side as its nearest edge or corner is."""
    x0, y0, x1, y1 = box
    samples = [(x, y) for x in (x0, (x0 + x1) / 2, x1) for y in (y0, (y0 + y1) / 2, y1)]
    best = []
    for i, a in enumerate(corners):
        b = corners[(i + 1) % len(corners)]
        near = min(samples, key=lambda p: _side_of_raw(p, a, b))
        dx, dy = b[0] - a[0], b[1] - a[1]
        l2 = dx * dx + dy * dy
        t = 0.0 if l2 == 0 else max(0.0, min(1.0, ((near[0] - a[0]) * dx + (near[1] - a[1]) * dy) / l2))
        best.append((_side_of_raw(near, a, b), i, t))
    best.sort()
    (d1, i1, t1), (d2, _, _) = best[0], best[1]
    if d1 > reach or d2 < d1 * AMBIGUITY_RATIO + AMBIGUITY_MARGIN_PT:
        return None
    return i1, round(t1, 3), round(d1, 1)


def _inside_polygon(point, corners) -> bool:
    inside = False
    j = len(corners) - 1
    for i, (xi, yi) in enumerate(corners):
        xj, yj = corners[j]
        if (yi > point[1]) != (yj > point[1]) and point[0] < (xj - xi) * (point[1] - yi) / (yj - yi) + xi:
            inside = not inside
        j = i
    return inside


def _corners(outline: dict | None, width: float, height: float):
    if not outline or outline.get("status") != "DRAFT_CLOSED":
        return None
    pts = [(p[0] * width, p[1] * height) for p in outline.get("points", []) if len(p) == 2]
    return pts if len(pts) >= 3 else None


def _distance_to_polygon(point, corners) -> float:
    return min(_side_of_raw(point, corners[i], corners[(i + 1) % len(corners)]) for i in range(len(corners)))


def _side_of_raw(p, a, b) -> float:
    dx, dy = b[0] - a[0], b[1] - a[1]
    l2 = dx * dx + dy * dy
    t = 0.0 if l2 == 0 else max(0.0, min(1.0, ((p[0] - a[0]) * dx + (p[1] - a[1]) * dy) / l2))
    return hypot(p[0] - (a[0] + t * dx), p[1] - (a[1] + t * dy))


# ---------------------------------------------------------------- features

def _width_in(text: str):
    found = _WIDTH.search(text)
    if not found:
        return None
    unit = found[2].lower()
    unit = "ft" if unit in ("feet", "foot", "ft") else "m"
    return {"value": float(found[1]), "unit": unit, "text": found[0]}


def _line_text_of(layout, piece: Piece) -> str:
    for line in layout.lines:
        if any(w.x0 <= piece.cx <= w.x1 and w.y0 <= piece.cy <= w.y1 for w in line.words):
            return _flat(line.text)
    return piece.text


def _near_line(piece: Piece, segments) -> bool:
    return any(s.length >= 15 and not s.dashed and _side_of_raw((piece.cx, piece.cy), s.a, s.b) <= ON_LINE_PT
               for s in segments)


def detect(layout, linework, outline: dict | None) -> list[dict]:
    """The boundary features on one drawing page. ``linework`` may be None when the drawing could not be redrawn."""
    width, height = layout.width, layout.height
    if width <= 0 or height <= 0:
        return []
    pieces = pieces_of(layout)
    entries, key_box = legend_of(layout)
    symbols = {e.symbol: e for e in entries if e.symbol and e.kind}
    corners = _corners(outline, width, height)
    segments = linework.segments if linework is not None else ()
    found: list[dict] = []

    def add(kind, piece, text, method, confidence, evidence, reach, extra_warnings=(), width_info=None, line=None):
        point = (piece.cx, piece.cy)
        item = {
            "kind": kind, "text": text[:120], "page_number": layout.page_number, "method": method,
            "region": [round(max(0.0, min(1.0, v)), 5) for v in
                       (piece.x0 / width, piece.y0 / height, piece.x1 / width, piece.y1 / height)],
            "rotation_deg": piece.angle, "confidence": confidence, "classification": "NEEDS_REVIEW",
            "evidence": evidence, "outline_edge": None, "edge_distance_pt": None, "along": None,
            "width": width_info, "line": line, "warnings": list(extra_warnings),
        }
        if corners:
            near = _distance_to_polygon(point, corners)
            if near > NEAR_LOT_PT:
                return
            if kind in ("NEIGHBOUR", "ROAD", "LANE", "PATH") and _inside_polygon(point, corners):
                return  # lettering inside the lot (its own label, a building) is not beside a boundary
            side = _side_of(point, corners, reach)
            if side:
                item["outline_edge"], item["along"], item["edge_distance_pt"] = side
        found.append(item)

    for n, piece in enumerate(pieces):
        if _inside(piece, key_box):
            continue
        text = piece.text.strip(" :.,;")
        if not text:
            continue
        turned = piece.turned
        base = "PDF_TEXT"
        confidence_text = "MEDIUM" if not turned else "LOW"
        evidence = "Text written on the plan" + (" (turned lettering, rebuilt from its pieces)" if turned else "")
        symbol = symbols.get(text)
        name = _BRACKETED_WIDTH.sub("", text)
        label = text
        if name != text:
            written = _width_in(text)
            label = f"{name} ({written['text']})" if written else text
        alone = turned or len(_line_text_of(layout, piece)) <= 32
        if symbol is not None and len(text) <= 3:
            on_line = _near_line(piece, segments)
            add(symbol.kind, piece, text, "LEGEND_SYMBOL", "HIGH" if on_line else "MEDIUM",
                f"Mark \"{text}\" defined by the plan's legend as \"{symbol.meaning}\""
                + (", lying on a drawn line" if on_line else ""), SYMBOL_REACH_PT, (LEGEND_WARNING,))
        elif _GATE.match(text):
            add("GATE", piece, text, base, confidence_text, evidence, LABEL_REACH_PT,
                ("A gate is an entrance feature. It is not a boundary role and does not show access rights.",))
        elif _LANE.match(name) and alone:
            add("LANE", piece, label, base, confidence_text, evidence, LABEL_REACH_PT, (NO_ACCESS,),
                _width_in(text) or _width_in(_line_text_of(layout, piece)))
        elif _PATH.match(name) and alone:
            add("PATH", piece, label, base, confidence_text, evidence, LABEL_REACH_PT, (NO_ACCESS,),
                _width_in(text) or _width_in(_line_text_of(layout, piece)))
        elif (_ROAD_WORD.match(name) or (turned and _ROAD.match(name))) and alone:
            if _STREET_LINE.search(_line_text_of(layout, piece)):
                continue
            add("ROAD", piece, label, base, confidence_text, evidence, ROAD_REACH_PT,
                (NO_ACCESS,) + (("Road Development Authority road, as lettered.",) if "RDA" in text.upper() else ()),
                _width_in(text) or _width_in(_line_text_of(layout, piece)))
        elif _BOUNDARY_MARK.match(text):
            add("BOUNDARY_MARK", piece, text, base, confidence_text, evidence, LABEL_REACH_PT)
        elif _WALL.match(text):
            add("WALL", piece, text, base, confidence_text, evidence, LABEL_REACH_PT)
        elif _FENCE.match(text):
            add("FENCE", piece, text, base, confidence_text, evidence, LABEL_REACH_PT)
        elif _RESERVATION.match(text):
            add("RESERVATION", piece, text, base, confidence_text, evidence, LABEL_REACH_PT, (NO_ACCESS,),
                _width_in(_line_text_of(layout, piece)))
    found += _neighbours(layout, pieces, key_box, corners, width, height, found)
    found += _street_lines(layout, entries, segments, corners, width, height, key_box)
    kept = sorted(found, key=lambda f: (f["outline_edge"] is None, f["page_number"], f["region"][1], f["region"][0]))
    for i, item in enumerate(kept[:MAX_FEATURES], start=1):
        item["id"] = f"f{i}"
    return kept[:MAX_FEATURES]


def _neighbours(layout, pieces, key_box, corners, width, height, found) -> list[dict]:
    """Owner labels printed beside the lot: stacked or adjacent capitalised words that are not drawing vocabulary."""
    if not corners:
        return []
    taken = [f["region"] for f in found]

    def covered(p):
        return any(r[0] * width - 1 <= p.cx <= r[2] * width + 1 and r[1] * height - 1 <= p.cy <= r[3] * height + 1
                   for r in taken)

    names = [p for p in pieces if not p.turned and _NAME.match(p.text.strip(" ,.:;")) and not _inside(p, key_box)
             and not covered(p)]
    blocks: list[list[Piece]] = []
    for p in sorted(names, key=lambda q: (q.cy, q.x0)):
        h = max(p.y1 - p.y0, 6.0)
        home = next((b for b in blocks if any(
            abs(q.cy - p.cy) <= 0.6 * h and 0 <= p.x0 - q.x1 <= 1.6 * h
            or 0 < p.cy - q.cy <= 1.9 * h and abs(q.cx - p.cx) <= max(q.x1 - q.x0, p.x1 - p.x0) * 0.8
            for q in b)), None)
        if home is None:
            blocks.append([p])
        else:
            home.append(p)
    out = []
    for block in blocks:
        words = [p.text.strip(" ,.:;") for p in block]
        if len(block) < 2 or len(block) > 4 or any(w.lower() in _NOT_NAMES for w in words):
            continue
        x0, y0 = min(p.x0 for p in block), min(p.y0 for p in block)
        x1, y1 = max(p.x1 for p in block), max(p.y1 for p in block)
        centre = ((x0 + x1) / 2, (y0 + y1) / 2)
        if _inside_polygon(centre, corners) or _distance_to_polygon(centre, corners) > NEAR_LOT_PT:
            continue
        side = _side_of_box((x0, y0, x1, y1), corners, LABEL_REACH_PT)
        item = {
            "kind": "NEIGHBOUR", "text": " ".join(words)[:120], "page_number": layout.page_number,
            "method": "PDF_TEXT", "region": [round(v, 5) for v in (x0 / width, y0 / height, x1 / width, y1 / height)],
            "rotation_deg": None, "confidence": "LOW", "classification": "NEEDS_REVIEW",
            "evidence": "A name printed beside the lot, taken to be a neighbouring owner's label",
            "outline_edge": None, "edge_distance_pt": None, "along": None, "width": None, "line": None,
            "warnings": ["An owner's name as written on the plan. It is not verified, and it is not a boundary role."],
        }
        if side:
            item["outline_edge"], item["along"], item["edge_distance_pt"] = side
        out.append(item)
    return out


def _line_distance(p, a, b) -> float:
    """Distance from a point to the infinite line through a and b."""
    length = hypot(b[0] - a[0], b[1] - a[1])
    if length == 0:
        return hypot(p[0] - a[0], p[1] - a[1])
    return abs((b[0] - a[0]) * (a[1] - p[1]) - (a[0] - p[0]) * (b[1] - a[1])) / length


def _side_of_line(a, b, corners):
    """The side a drawn line runs along: the one side it is parallel to (within a few degrees), reasonably near, and
    overlapping in length. If two sides qualify, the nearer must be less than half as far as the other, or none is
    chosen."""
    found = []
    for i, c in enumerate(corners):
        d = corners[(i + 1) % len(corners)]
        diff = abs(_angle(a, b) - _angle(c, d))
        if min(diff, 180 - diff) > MAX_PARALLEL_DEG:
            continue
        mid = ((a[0] + b[0]) / 2, (a[1] + b[1]) / 2)
        gap = _line_distance(mid, c, d)
        dx, dy = d[0] - c[0], d[1] - c[1]
        l2 = dx * dx + dy * dy
        ts = [((p[0] - c[0]) * dx + (p[1] - c[1]) * dy) / l2 for p in (a, b)]
        if gap <= STREET_LINE_REACH_PT and max(ts) > 0.1 and min(ts) < 0.9:
            found.append((gap, i, max(0.0, min(1.0, sum(ts) / 2))))
    found.sort()
    if not found or (len(found) > 1 and found[0][0] * 2 > found[1][0]):
        return None
    return found[0][1], round(found[0][2], 3), round(found[0][0], 1)


def _angle(a, b) -> float:
    return degrees(atan2(b[1] - a[1], b[0] - a[0])) % 180.0


def _street_lines(layout, entries, segments, corners, width, height, key_box) -> list[dict]:
    """Lines drawn in the colour the legend gives to the street line, beside the lot.

    The legend row shows a sample of the line. A colour counts only when that sample has one colour that is not the
    plan's ordinary black, and only pieces of that colour outside the key are read.
    """
    legend = next((e for e in entries if _STREET_LINE.search(e.meaning)), None)
    if legend is None or not segments or key_box is None:
        return []
    sample = [s for s in segments if s.stroke and s.stroke != _BLACK
              and legend.box[1] - 6 <= (s.a[1] + s.b[1]) / 2 <= legend.box[3] + 6
              and max(s.a[0], s.b[0]) <= legend.box[2] and key_box[0] - SAMPLE_MARGIN_PT <= min(s.a[0], s.b[0])
              and (s.a[0] + s.b[0]) / 2 < legend.box[0] + 40]
    colours = {s.stroke for s in sample}
    if len(colours) != 1:
        return []
    style = next(iter(colours))

    def in_key(s) -> bool:
        mx, my = (s.a[0] + s.b[0]) / 2, (s.a[1] + s.b[1]) / 2
        return key_box[0] - SAMPLE_MARGIN_PT <= mx <= key_box[2] and key_box[1] <= my <= key_box[3]

    candidates = [s for s in segments if s.stroke == style and s.length >= 2 and not in_key(s)]
    # One run is the pieces lying on one straight line.
    runs: list[list] = []
    for s in sorted(candidates, key=lambda q: -q.length):
        for run in runs:
            head = run[0]
            diff = abs(_angle(s.a, s.b) - _angle(head.a, head.b))
            if min(diff, 180 - diff) < 12 and _line_distance(s.a, head.a, head.b) < 3 \
                    and _line_distance(s.b, head.a, head.b) < 3:
                run.append(s)
                break
        else:
            runs.append([s])
    width_info = _width_in(legend.meaning)
    out = []
    for run in runs:
        pts = [p for s in run for p in (s.a, s.b)]
        far = max(((p, q) for p in pts for q in pts), key=lambda pq: hypot(pq[0][0] - pq[1][0], pq[0][1] - pq[1][1]))
        a, b = far
        if hypot(a[0] - b[0], a[1] - b[1]) < 30:
            continue
        mid = ((a[0] + b[0]) / 2, (a[1] + b[1]) / 2)
        item = {
            "kind": "STREET_LINE", "text": _flat(legend.meaning)[:120], "page_number": layout.page_number,
            "method": "VECTOR_STYLE", "region": [round(max(0.0, min(1.0, v)), 5) for v in (
                min(a[0], b[0]) / width, min(a[1], b[1]) / height, max(a[0], b[0]) / width, max(a[1], b[1]) / height)],
            "rotation_deg": None, "confidence": "MEDIUM", "classification": "NEEDS_REVIEW",
            "evidence": "A line drawn in the colour the plan's legend gives to the street line",
            "outline_edge": None, "edge_distance_pt": None, "along": None, "width": width_info,
            "line": [round(a[0] / width, 5), round(a[1] / height, 5), round(b[0] / width, 5), round(b[1] / height, 5)],
            "warnings": ["A street line drawn on the plan. It does not establish a setback or building line."],
        }
        if corners:
            side = _side_of_line(a, b, corners)
            if side:
                item["outline_edge"], item["along"], item["edge_distance_pt"] = side
        out.append(item)
    return out
