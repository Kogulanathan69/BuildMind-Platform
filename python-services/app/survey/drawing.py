"""Candidates read from the linework of a VECTOR survey plan. Local only (Poppler, Tesseract, numpy, shapely).

Everything produced here is unverified and relative to the page as drawn:

* a dimension candidate is a value lettered beside a line that ends in two arrowheads. It is not a boundary length;
* CAD drawings often letter those values as strokes, so the strokes are redrawn level and read by local OCR. A value
  is offered only when differently drawn copies read the same;
* no unit is assumed. The stated scale is only compared with what the values would imply, never used to measure;
* an outline is offered only when the drawing's own lines close around the lot label. A gap is bridged only where the
  same straight line continues across it (at most BRIDGE_GAP_PT), and only if the shape is the same at several snapping
  tolerances; a missing side or an off-line gap is never bridged or invented;
* north is offered as a direction only for an arrow the drawing itself labels "N", and only as a direction on the page.
  An isolated, symmetric, tapered needle-like symbol without that label is reported as a SYMBOL: where it is and the
  line it lies along, never which end is north.
"""
import os
import re
import shutil
import tempfile
import time
import xml.etree.ElementTree as ElementTree
from dataclasses import dataclass
from math import atan2, ceil, cos, degrees, hypot, radians, sin
from statistics import median

import numpy as np
from shapely.geometry import LineString, Point, Polygon
from shapely.ops import polygonize, unary_union

from app.survey import features, ocr, ocr_image
from app.survey.layout import PageLayout, poppler_layouts
from app.survey.tables import find_tables

TOTAL_SECONDS = 20
TOOL_TIMEOUT_SECONDS = 10
MAX_SVG_BYTES = 30 * 1024 * 1024
MAX_SEGMENTS = 60_000
MAX_DIMENSIONS = 30
MAX_OUTLINE_SEGMENTS = 4_000
MAX_OPEN_SEGMENTS = 40
MIN_DIMENSION_PT = 30.0
LABEL_REACH_PT = 32.0
LABEL_STROKE_PT = 26.0
MIN_READING_CONFIDENCE = 70.0
RENDERINGS = ((40, 4), (56, 5), (48, 4))  # glyph height and pen width, in pixels
SCALE_TOLERANCE = 0.05
SNAP_PT = 1.5
PT_TO_MM = 25.4 / 72

CANDIDATE_WARNING = ("A value lettered beside a dimension line. It is not a boundary length until you assign it to a "
                     "side and confirm it.")
OUTLINE_WARNING = ("Traced from the drawing's own lines, in page coordinates. It has no position on the ground and may "
                   "include lines that are not boundaries. Check every side.")
RECONSTRUCTION_WARNING = ("Some sides of the lot are drawn with gaps (dotted, dashed or interrupted lines). Where the same "
                          "straight line continues across a gap of at most 12 points, the pieces were treated as one "
                          "line, and closed shapes drawn inside the lot, such as buildings, were included. The shape "
                          "was kept only because it came out the same at several tolerances. Check every side.")
NORTH_WARNING = "A direction on the page, taken from the drawing's own arrow. It is not geographic north."
SYMBOL_WARNING = ("A symbol shaped like a north arrow is drawn here, but it is not labelled N, so the drawing does not "
                  "say which end is north. This is not geographic north; confirm the direction yourself.")
SYMBOL_MIN_STROKES = 60
SYMBOL_MIN_WIDTH_PT = 4.0
SYMBOL_LENGTH_PT = (25.0, 160.0)
SYMBOL_ASPECT = (4.0, 30.0)
SYMBOL_MIN_SYMMETRY = 0.6
SYMBOL_MAX_END_WIDTH = 0.4  # each end must be narrower than this share of the widest part
SYMBOL_JOIN_PT = 3.0
# Reconstruction across small gaps. A gap is bridged only where the SAME straight line continues across it.
BRIDGE_GAP_PT = 12.0        # widest gap in one straight line (a dotted or dashed stretch, a lettered symbol)
BRIDGE_ANGLE_DEG = 2.0      # pieces must run the same way as the line they continue
BRIDGE_OFFSET_PT = 1.5      # ... and lie on it, to within a drawn line's own width
BRIDGE_MIN_COVER = 0.5      # at least half of a bridged run is actually drawn
MIN_PIECE_PT = 5.0          # shorter strokes are lettering or dots, never sides, unless they continue a line
RECON_SNAPS_PT = (2.0, 3.0, 4.0, 5.0, 6.0, 8.0)
RECON_AGREEMENT = 0.97      # two neighbouring tolerances must give the same shape
SPIKE_PT = 3.0              # slivers and spikes thinner than this are drawing noise, not parts of the lot
EXTENT_TOLERANCE = 0.08     # a shape this close to the reported extent, at the stated scale, agrees with it
MAX_CANDIDATES = 3
EXTENT_WARNING = ("This shape was chosen because its size at the stated scale agrees with the area the document "
                  "reports. That is a cross-check, not a survey measurement. Check every side.")
MISMATCH_WARNING = ("The size of this shape at the stated scale does not agree with the area the document reports, "
                    "so it may be a building or only part of the land. Check it carefully.")
CHOOSE_REASON = "No shape could be confirmed as your land, so none was chosen. Pick one that is, or draw your own."
_NUMBER = re.compile(r"\d{1,4}(?:[.,]\d{1,3})?")


@dataclass(frozen=True)
class Segment:
    a: tuple[float, float]
    b: tuple[float, float]
    dashed: bool = False
    stroke: str | None = None

    @property
    def length(self) -> float:
        return hypot(self.b[0] - self.a[0], self.b[1] - self.a[1])


@dataclass(frozen=True)
class Arrow:
    tip: tuple[float, float]
    direction: tuple[float, float]


@dataclass(frozen=True)
class Linework:
    width: float
    height: float
    segments: tuple[Segment, ...]
    arrows: tuple[Arrow, ...]


def analyse_drawing(pdf_bytes: bytes, page_number: int = 1, stated_scale: str | None = None,
                    layout: PageLayout | None = None, extent_m2: float | None = None) -> dict:
    result = _empty(page_number)
    if shutil.which("pdftocairo") is None:
        result["notes"].append("Drawing analysis is not available on this server.")
        return result
    try:
        with tempfile.TemporaryDirectory(prefix="bm-drawing-") as work:
            os.chmod(work, 0o700)
            linework = _linework(pdf_bytes, page_number, work)
            if linework is None:
                result["notes"].append("The drawing on this page could not be read.")
                return result
            if layout is None:
                layout = next((p for p in poppler_layouts(pdf_bytes) if p.page_number == page_number), None)
            result.update(analysed=True, page_width=linework.width, page_height=linework.height)
            if not linework.segments:
                result["notes"].append("This page has no vector linework, so lines and dimensions were not analysed.")
            lines, used = _dimension_lines(linework)
            result["dimensions"] = _read_dimensions(linework, lines, layout, work, result["notes"])
            result["scale"] = _scale(result["dimensions"], linework, stated_scale)
            # Where the lettered values contradict the stated scale, sizes on this page cannot be compared.
            comparable = result["scale"]["status"] != "INCONSISTENT"
            result["outline"] = _outline(linework, lines, layout,
                                         _extent_points(extent_m2, stated_scale) if comparable else None)
            result["north"] = _north(linework, used, layout)
            result["features"] = features.detect(layout, linework, result["outline"]) if layout else []
    except (ocr.OcrUnavailable, ocr.OcrFailed, OSError, ValueError, ElementTree.ParseError, TimeoutError):
        result["notes"].append("Drawing analysis did not finish; the page was not analysed.")
    except Exception:  # untrusted input: fail closed with a fixed message and no document content
        result = _empty(page_number)
        result["notes"].append("Drawing analysis failed.")
    return result


def _empty(page_number: int) -> dict:
    return {"analysed": False, "page_number": page_number, "page_width": 0.0, "page_height": 0.0, "dimensions": [],
            "scale": {"stated": None, "implied_if_metres": None, "status": "UNVERIFIED", "warning": None},
            "outline": _no_outline("The drawing was not analysed."),
            "north": {"status": "UNAVAILABLE", "reference": "DOCUMENT_RELATIVE", "angle_deg": None, "axis_deg": None,
                  "region": None},
            "notes": [], "features": []}


# ---------------------------------------------------------------- vector linework


def _linework(pdf_bytes: bytes, page_number: int, work: str) -> Linework | None:
    source, target = os.path.join(work, "in.pdf"), os.path.join(work, "page.svg")
    with open(source, "wb") as handle:
        handle.write(pdf_bytes)
    run = ocr.sandboxed_run(["pdftocairo", "-svg", "-f", str(page_number), "-l", str(page_number), source, target],
                            work, TOOL_TIMEOUT_SECONDS)
    if run.returncode != 0 or not os.path.exists(target) or os.path.getsize(target) > MAX_SVG_BYTES:
        return None
    root = ElementTree.parse(target).getroot()
    box = [float(v) for v in root.get("viewBox", "0 0 0 0").split()]
    segments: list[Segment] = []
    arrows: list[Arrow] = []
    _walk(root, (1.0, 0.0, 0.0, 1.0, 0.0, 0.0), segments, arrows)
    if box[2] <= 0 or box[3] <= 0:
        return None
    return Linework(box[2], box[3], tuple(segments), tuple(arrows))


def _matrix(text: str | None, outer):
    found = re.search(r"matrix\(([^)]+)\)", text or "")
    if not found:
        return outer
    a, b, c, d, e, f = (float(v) for v in re.split(r"[,\s]+", found[1].strip()))
    A, B, C, D, E, F = outer
    return (A * a + C * b, B * a + D * b, A * c + C * d, B * c + D * d, A * e + C * f + E, B * e + D * f + F)


def _walk(element, transform, segments: list, arrows: list, depth: int = 0) -> None:
    for child in element:
        tag = child.tag.rsplit("}", 1)[-1]
        if tag in ("defs", "clipPath", "mask", "pattern", "symbol") or depth > 40:
            continue
        local = _matrix(child.get("transform"), transform)
        if tag == "path" and len(segments) < MAX_SEGMENTS:
            _path(child, local, segments, arrows)
        _walk(child, local, segments, arrows, depth + 1)


def _style(element, name: str) -> str | None:
    found = re.search(rf"(?:^|;)\s*{name}\s*:\s*([^;]+)", element.get("style", ""))
    return found[1].strip() if found else element.get(name)


def _path(element, m, segments: list, arrows: list) -> None:
    stroke, fill = _style(element, "stroke"), _style(element, "fill")
    dashed = (_style(element, "stroke-dasharray") or "none") != "none"
    subpaths: list[list[tuple[float, float]]] = []

    def at(x, y):
        return (m[0] * x + m[2] * y + m[4], m[1] * x + m[3] * y + m[5])

    for command, numbers in re.findall(r"([MLCZ])([^MLCZ]*)", element.get("d", "")):
        values = [float(v) for v in numbers.replace(",", " ").split()]
        if command == "M" and len(values) >= 2:
            subpaths.append([at(*values[:2])])
        elif not subpaths:
            continue
        elif command == "L" and len(values) >= 2:
            subpaths[-1].append(at(*values[:2]))
        elif command == "C" and len(values) >= 6:
            start = subpaths[-1][-1]
            one, two, end = at(*values[0:2]), at(*values[2:4]), at(*values[4:6])
            middle = tuple((start[i] + 3 * one[i] + 3 * two[i] + end[i]) / 8 for i in (0, 1))
            subpaths[-1] += [middle, end]
        elif command == "Z":
            subpaths[-1].append(subpaths[-1][0])
    for points in subpaths:
        # A solid, elongated triangle is an arrowhead whether or not it is outlined too; its sides are not lines.
        arrow = _arrow(points) if fill != "none" else None
        if arrow:
            arrows.append(arrow)
        elif stroke and stroke != "none":
            segments.extend(Segment(p, q, dashed, stroke) for p, q in zip(points, points[1:]) if p != q)


def _arrow(points) -> Arrow | None:
    corners: list[tuple[float, float]] = []
    for p in points:
        if all(hypot(p[0] - q[0], p[1] - q[1]) > 0.05 for q in corners):
            corners.append(p)
    if len(corners) != 3:
        return None
    sides = [(hypot(corners[i][0] - corners[j][0], corners[i][1] - corners[j][1]), i, j)
             for i, j in ((0, 1), (1, 2), (2, 0))]
    base, i, j = min(sides)
    tip = corners[3 - i - j]
    middle = ((corners[i][0] + corners[j][0]) / 2, (corners[i][1] + corners[j][1]) / 2)
    length = hypot(tip[0] - middle[0], tip[1] - middle[1])
    if not 2 <= length <= 40 or length < 1.2 * base:
        return None
    return Arrow(tip, ((tip[0] - middle[0]) / length, (tip[1] - middle[1]) / length))


# ---------------------------------------------------------------- dimension lines


def _local(point, origin, u) -> tuple[float, float]:
    """(distance along the line, distance to its side) in a frame whose x runs along ``u``."""
    dx, dy = point[0] - origin[0], point[1] - origin[1]
    return dx * u[0] + dy * u[1], -dx * u[1] + dy * u[0]


def _on_line(segment: Segment, origin, u, length: float, slack: float = 1.0) -> float:
    (a0, h0), (a1, h1) = _local(segment.a, origin, u), _local(segment.b, origin, u)
    if abs(h0) > slack or abs(h1) > slack:
        return 0.0
    return max(0.0, min(max(a0, a1), length) - max(min(a0, a1), 0.0))


def _dimension_lines(linework: Linework):
    """Pairs of arrowheads pointing away from each other along a drawn line. Returns the lines and arrows used."""
    pairs = []
    arrows = linework.arrows[:2000]
    for i, one in enumerate(arrows):
        for j in range(i + 1, len(arrows)):
            two = arrows[j]
            if one.direction[0] * two.direction[0] + one.direction[1] * two.direction[1] > -0.98:
                continue
            dx, dy = two.tip[0] - one.tip[0], two.tip[1] - one.tip[1]
            length = hypot(dx, dy)
            if length < MIN_DIMENSION_PT:
                continue
            u = (dx / length, dy / length)
            if one.direction[0] * u[0] + one.direction[1] * u[1] > -0.98 or abs(_local(two.tip, one.tip, u)[1]) > 1.5:
                continue
            pairs.append((length, i, j, u))
    lines, used = [], set()
    for length, i, j, u in sorted(pairs):
        if i in used or j in used or len(lines) >= MAX_DIMENSIONS:
            continue
        origin = arrows[i].tip
        if sum(_on_line(s, origin, u, length) for s in linework.segments) < 0.4 * length:
            continue
        # Drafting convention: values read from the bottom or from the right-hand side of the sheet.
        end = arrows[j].tip
        if u[0] < -0.01 or (abs(u[0]) <= 0.01 and u[1] > 0):
            origin, end, u = end, origin, (-u[0], -u[1])
        lines.append((origin, end, u, length))
        used |= {i, j}
    return lines, used


def _label_strokes(linework: Linework, line) -> list[list[tuple]]:
    """Short strokes beside the middle of a dimension line, one cluster per side, in the line's own frame."""
    origin, _, u, length = line
    sides: dict[int, list] = {1: [], -1: []}
    for segment in linework.segments:
        if segment.length > LABEL_STROKE_PT or _on_line(segment, origin, u, length) > 0:
            continue
        p, q = _local(segment.a, origin, u), _local(segment.b, origin, u)
        along, side = (p[0] + q[0]) / 2, (p[1] + q[1]) / 2
        if not 14 <= along <= length - 14 or not 0.8 <= abs(side) <= LABEL_REACH_PT:
            continue
        sides[1 if side > 0 else -1].append((p, q, segment))
    clusters = []
    for strokes in sides.values():
        strokes.sort(key=lambda s: min(s[0][0], s[1][0]))
        groups: list[list] = []
        reach = 0.0
        for stroke in strokes:
            low, high = sorted((stroke[0][0], stroke[1][0]))
            if groups and low - reach <= 9:
                groups[-1].append(stroke)
                reach = max(reach, high)
            else:
                groups.append([stroke])
                reach = high
        if groups:
            best = min(groups, key=lambda g: abs(median((s[0][0] + s[1][0]) / 2 for s in g) - length / 2))
            if len(best) >= 2:
                clusters.append(best)
    return sorted(clusters, key=lambda g: min(abs(s[0][1] + s[1][1]) for s in g))


def _raster(strokes, turned: bool, glyph_px: int, pen: int) -> np.ndarray:
    sign = -1.0 if turned else 1.0
    points = [(sign * p[0], sign * p[1]) for stroke in strokes for p in stroke[:2]]
    xs, ys = [p[0] for p in points], [p[1] for p in points]
    scale = glyph_px / max(max(ys) - min(ys), 4.0)
    scale = min(scale, 1400 / max(max(xs) - min(xs), 1.0))
    margin = glyph_px // 2
    width = ceil((max(xs) - min(xs)) * scale) + 2 * margin
    height = ceil((max(ys) - min(ys)) * scale) + 2 * margin
    image = np.full((height, width), 255, dtype=np.uint8)
    for stroke in strokes:
        (ax, ay), (bx, by) = [((sign * p[0] - min(xs)) * scale + margin, (sign * p[1] - min(ys)) * scale + margin)
                              for p in stroke[:2]]
        steps = max(2, int(hypot(bx - ax, by - ay) * 2))
        for t in np.linspace(0, 1, steps):
            x, y = int(round(ax + (bx - ax) * t)), int(round(ay + (by - ay) * t))
            image[max(0, y - pen // 2):y + (pen + 1) // 2, max(0, x - pen // 2):x + (pen + 1) // 2] = 0
    return image


def _tesseract(image: np.ndarray, work: str) -> tuple[str, float]:
    path = os.path.join(work, "label.pgm")
    ocr_image.write_pgm(path, image)
    run = ocr.sandboxed_run(["tesseract", path, "stdout", "-l", "eng", "--psm", "7", "-c",
                             "tessedit_char_whitelist=0123456789.,", "tsv"], work, TOOL_TIMEOUT_SECONDS)
    words, scores = [], []
    for row in run.stdout.decode("utf-8", "replace").splitlines()[1:]:
        cells = row.split("\t")
        if len(cells) == 12 and cells[11].strip():
            words.append(cells[11].strip())
            scores.append(float(cells[10]))
    return "".join(words), min(scores, default=0.0)


def _read_strokes(strokes, work: str, deadline: float) -> tuple[str, bool] | None:
    """The same strokes drawn three ways. A value needs two matching readings, one of them confident, and no
    reading of a different number."""
    for turned in (False, True):
        readings = []
        for glyph_px, pen in RENDERINGS:
            if time.monotonic() > deadline:
                raise TimeoutError
            text, confidence = _tesseract(_raster(strokes, turned, glyph_px, pen), work)
            text = text.strip(".,")
            if _NUMBER.fullmatch(text):
                readings.append((text, confidence))
        if (len(readings) >= 2 and len({text.replace(",", ".") for text, _ in readings}) == 1
                and max(confidence for _, confidence in readings) >= MIN_READING_CONFIDENCE):
            return readings[0][0], turned
    return None


def _region(points, linework: Linework, pad: float = 2.0) -> list[float]:
    xs, ys = [p[0] for p in points], [p[1] for p in points]

    def clip(value, size):
        return round(min(1.0, max(0.0, value / size)), 4)

    return [clip(min(xs) - pad, linework.width), clip(min(ys) - pad, linework.height),
            clip(max(xs) + pad, linework.width), clip(max(ys) + pad, linework.height)]


def _normal(point, linework: Linework) -> list[float]:
    return _region([point], linework, 0.0)[:2]


def _text_value(layout: PageLayout | None, line):
    if layout is None:
        return None
    origin, _, u, length = line
    near = []
    for row in layout.lines:
        for word in row.words:
            along, side = _local((word.cx, word.cy), origin, u)
            if 0.15 * length <= along <= 0.85 * length and abs(side) <= LABEL_REACH_PT:
                text = word.text.strip(".,:;")
                if _NUMBER.fullmatch(text) and ("." in text or "," in text):
                    near.append((abs(side), text, word))
    return min(near, key=lambda n: n[0])[1:] if near else None


def _read_dimensions(linework: Linework, lines, layout, work: str, notes: list) -> list[dict]:
    deadline = time.monotonic() + TOTAL_SECONDS
    can_read = shutil.which("tesseract") is not None
    if lines and not can_read:
        notes.append("Local OCR is not available, so values lettered as strokes were not read.")
    found = []
    for line in lines:
        origin, end, _, length = line
        entry = {"value": None, "original_text": None, "unit": None, "unit_status": "NOT_STATED",
                 "status": "UNREADABLE", "method": "VECTOR_OCR",
                 "line": _normal(origin, linework) + _normal(end, linework),
                 "region": _region([origin, end], linework), "length_pt": round(length, 2),
                 "warnings": [CANDIDATE_WARNING]}
        written = _text_value(layout, line)
        if written:
            text, word = written
            _accept(entry, text, "PDF_TEXT", _region([(word.x0, word.y0), (word.x1, word.y1)], linework))
        else:
            clusters = _label_strokes(linework, line)
            for strokes in clusters:
                area = _region([p for s in strokes for p in (s[2].a, s[2].b)], linework)
                entry["region"] = area
                try:
                    read = _read_strokes(strokes, work, deadline) if can_read else None
                except TimeoutError:
                    notes.append("Drawing analysis reached its time limit; some values were not read.")
                    can_read, read = False, None
                if read:
                    _accept(entry, read[0], "VECTOR_OCR", area)
                    if read[1]:
                        entry["warnings"].append("The value is lettered against the usual reading direction.")
                    break
            if entry["status"] == "UNREADABLE":
                entry["warnings"].append("A dimension line was found but its value could not be read reliably. "
                                         "Read it on the plan and enter it yourself.")
        found.append(entry)
    return found


def _accept(entry: dict, text: str, method: str, region: list[float]) -> None:
    value = float(text.replace(",", "."))
    if value <= 0:
        return
    entry.update(value=value, original_text=text, status="CANDIDATE", method=method, region=region)
    entry["warnings"].append("No unit is written beside the value.")
    if "," in text:
        entry["warnings"].append("The decimal mark reads as a comma.")


# ---------------------------------------------------------------- scale, outline, north


def _scale(dimensions: list[dict], linework: Linework, stated: str | None) -> dict:
    found = re.fullmatch(r"\s*1\s*:\s*(\d{2,6})\s*", stated or "")
    result = {"stated": stated, "implied_if_metres": None, "status": "UNVERIFIED", "warning": None}
    implied = [d["value"] * 1000 / (d["length_pt"] * PT_TO_MM) for d in dimensions if d["value"]]
    if not implied:
        return result
    middle = median(implied)
    if (max(implied) - min(implied)) / middle > 1.2 * SCALE_TOLERANCE:
        result["warning"] = ("The lettered values imply different scales on this page. Do not measure distances "
                             "from it.")
        return result
    result["implied_if_metres"] = round(middle)
    if not found:
        return result
    declared = int(found[1])
    if abs(middle - declared) / declared > SCALE_TOLERANCE:
        result.update(status="INCONSISTENT", warning=(
            f"The stated scale is 1:{declared}, but the lettered values imply about 1:{round(middle)} on this page "
            "if they are metres. Do not measure distances from this page."))
    else:
        result.update(status="NOT_CALIBRATED", warning=(
            "The lettered values agree with the stated scale if they are metres. This is not a calibration; do not "
            "measure distances from this page."))
    return result


def _no_outline(reason: str, open_segments: list | None = None) -> dict:
    return {"status": "UNAVAILABLE", "reference": "DOCUMENT_RELATIVE", "points": [], "edges": [],
            "open_segments": open_segments or [], "reason": reason, "warnings": [], "candidates": []}


def _closed_outline(ring: list, linework: Linework, warnings: list) -> dict:
    return {"status": "DRAFT_CLOSED", "reference": "DOCUMENT_RELATIVE",
            "points": [_normal(p, linework) for p in ring],
            "edges": [{"from": i, "to": (i + 1) % len(ring), "dimension_index": None} for i in range(len(ring))],
            "open_segments": [], "reason": None, "warnings": warnings, "candidates": []}


def _extent_points(extent_m2: float | None, stated_scale: str | None) -> float | None:
    """The reported extent as an area on the page, in square points, if the sheet is at its stated scale."""
    found = re.fullmatch(r"\s*1\s*:\s*(\d{2,6})\s*", stated_scale or "")
    if not extent_m2 or not found or int(found[1]) == 0:
        return None
    return extent_m2 / (PT_TO_MM / 1000 * int(found[1])) ** 2


def _lot_label(layout: PageLayout | None) -> tuple[float, float] | None:
    if layout is None:
        return None
    labels = []
    for row in layout.lines:
        for group in row.segments():
            text = " ".join(w.text for w in group).strip(" .,:;")
            if re.fullmatch(r"(?i:lot)\s+(?:\d{1,4}[A-Z]?|[A-Z]\d{0,3})", text):
                labels.append(((group[0].x0 + group[-1].x1) / 2, sum(w.cy for w in group) / len(group)))
    return labels[0] if len(labels) == 1 else None


def _outline(linework: Linework, dimension_lines, layout, extent: float | None = None) -> dict:
    """The shape around the lot label, cross-checked against the reported extent. The label is not always written
    inside its lot (a neighbouring lot or a road is often the only one lettered), so closed shapes are also compared
    by size, and offered for the customer to choose when the drawing does not settle it."""
    label = _lot_label(layout)
    labelled = _outline_at_label(linework, dimension_lines, label)
    closed = labelled["status"] == "DRAFT_CLOSED"

    def agrees(area: float) -> bool:
        return extent is not None and abs(area - extent) <= EXTENT_TOLERANCE * extent

    def page_area(points: list) -> float:
        return Polygon([(x * linework.width, y * linework.height) for x, y in points]).area

    if closed and (extent is None or agrees(page_area(labelled["points"]))):
        return labelled
    shapes = _stable_shapes(linework, dimension_lines, layout)
    matching = [s for s in shapes if agrees(s.area)]
    if label is not None and len(matching) != 1:
        around = [s for s in (matching or shapes) if s.contains(Point(label))]
        if extent is None and len(around) == 1:
            return _closed_outline(list(around[0].exterior.coords)[:-1], linework,
                                   [OUTLINE_WARNING, RECONSTRUCTION_WARNING])
        matching = around if matching and len(around) == 1 else matching
    if len(matching) == 1:
        return _closed_outline(list(matching[0].exterior.coords)[:-1], linework, [OUTLINE_WARNING, EXTENT_WARNING])
    if closed:
        labelled["warnings"].append(MISMATCH_WARNING)
        return labelled
    # Shapes drawn inside another shape are buildings or details, not a second choice for the land.
    outer = [s for s in (matching or shapes)
             if not any(o is not s and o.area > s.area and o.buffer(SPIKE_PT).contains(s) for o in shapes)]
    if outer:
        labelled["reason"] = CHOOSE_REASON
        labelled["candidates"] = [
            {"points": [_normal(p, linework) for p in list(s.exterior.coords)[:-1]], "matches_extent": agrees(s.area)}
            for s in sorted(outer, key=lambda s: -s.area)[:MAX_CANDIDATES]]
    return labelled


def _outline_at_label(linework: Linework, dimension_lines, label) -> dict:
    if label is None:
        return _no_outline("No single lot label was found on the drawing, so no shape was chosen.")
    solid = [s for s in linework.segments if not s.dashed and s.length >= 15
             and not any(_on_line(s, line[0], line[2], line[3]) > 0.8 * s.length for line in dimension_lines)]
    solid = sorted(solid, key=lambda s: -s.length)[:MAX_OUTLINE_SEGMENTS]
    nodes: list[tuple[float, float]] = []

    def snap(point):
        for node in nodes:
            if abs(node[0] - point[0]) <= SNAP_PT and abs(node[1] - point[1]) <= SNAP_PT:
                return node
        nodes.append(point)
        return point

    drawn = [(a, b) for a, b in ((snap(s.a), snap(s.b)) for s in solid) if a != b]
    centre = Point(label)
    faces = [f for f in polygonize(unary_union([LineString(pair) for pair in drawn]))
             if f.contains(centre) and 400 <= f.area <= 0.5 * linework.width * linework.height] if drawn else []
    if faces:
        ring = list(min(faces, key=lambda f: f.area).simplify(1.0).exterior.coords)[:-1]
        if 3 <= len(ring) <= 40:
            return _closed_outline(ring, linework, [OUTLINE_WARNING])
    rebuilt = _reconstruct(linework, dimension_lines, centre)
    if rebuilt is not None:
        return _closed_outline(list(rebuilt.exterior.coords)[:-1], linework, [OUTLINE_WARNING, RECONSTRUCTION_WARNING])
    near = sorted(drawn, key=lambda pair: LineString(pair).distance(centre))[:MAX_OPEN_SEGMENTS]
    return _no_outline("The lines around the lot label do not form a closed shape, even after pieces of the same straight line were joined across gaps of up to 12 points. Nothing else was joined up.",
                       [_normal(a, linework) + _normal(b, linework) for a, b in near])


def _angle(segment: Segment) -> float:
    return degrees(atan2(segment.b[1] - segment.a[1], segment.b[0] - segment.a[0])) % 180


def _bridged_runs(long_segments: list[Segment], pieces: list[Segment]) -> list[tuple]:
    """Straight runs: long strokes on one line, plus the short pieces lying on that line, joined across gaps of at
    most BRIDGE_GAP_PT. A gap between lines that are not the same line is never bridged."""
    lines: list[dict] = []
    for segment in sorted(long_segments, key=lambda s: -s.length):
        angle = _angle(segment)
        for line in lines:
            if min(abs(angle - line["angle"]), 180 - abs(angle - line["angle"])) > BRIDGE_ANGLE_DEG:
                continue
            if all(abs(_local(p, line["origin"], line["u"])[1]) <= BRIDGE_OFFSET_PT for p in (segment.a, segment.b)):
                line["members"].append(segment)
                break
        else:
            lines.append({"angle": angle, "u": (cos(radians(angle)), sin(radians(angle))), "origin": segment.a,
                          "members": [segment]})
    runs = []
    for line in lines:
        origin, u = line["origin"], line["u"]
        spans = [(min(_local(s.a, origin, u)[0], _local(s.b, origin, u)[0]),
                  max(_local(s.a, origin, u)[0], _local(s.b, origin, u)[0])) for s in line["members"]]
        for piece in pieces:
            if all(abs(_local(p, origin, u)[1]) <= BRIDGE_OFFSET_PT for p in (piece.a, piece.b)):
                turn = min(abs(_angle(piece) - line["angle"]), 180 - abs(_angle(piece) - line["angle"]))
                if piece.length < 1.0 or turn <= 3 * BRIDGE_ANGLE_DEG:
                    spans.append((min(_local(piece.a, origin, u)[0], _local(piece.b, origin, u)[0]),
                                  max(_local(piece.a, origin, u)[0], _local(piece.b, origin, u)[0])))
        spans.sort()
        merged: list[list[float]] = []
        for low, high in spans:
            if merged and low - merged[-1][1] <= BRIDGE_GAP_PT:
                merged[-1][2] += max(0.0, high - max(low, merged[-1][1]))
                merged[-1][1] = max(merged[-1][1], high)
            else:
                merged.append([low, high, high - low])
        for low, high, drawn in merged:
            if high - low >= 15 and drawn >= BRIDGE_MIN_COVER * (high - low):
                runs.append(((origin[0] + u[0] * low, origin[1] + u[1] * low),
                             (origin[0] + u[0] * high, origin[1] + u[1] * high)))
    return runs


def _shared(a, b) -> float:
    return a.boundary.intersection(b.boundary.buffer(0.5)).length


def _with_structures(lot: Polygon, others: list) -> Polygon:
    merged = [lot]
    changed = True
    while changed:
        changed = False
        for face in others:
            if any(face is m for m in merged) or face.area > 0.6 * lot.area:
                continue
            if face.convex_hull.area > 1.05 * face.area:
                continue
            current = unary_union(merged)
            if _shared(face, current) < 0.4 * face.length:
                continue
            neighbours = [o for o in others if o is not face and not any(o is m for m in merged)
                          and o.area >= 400 and _shared(face, o) >= 10]
            if neighbours:
                continue
            merged.append(face)
            changed = True
    return unary_union(merged)


def _lot_at(pairs: list[tuple], snap: float, centre: Point, page_area: float) -> Polygon | None:
    nodes: list[tuple[float, float]] = []

    def snapped(point):
        for node in nodes:
            if abs(node[0] - point[0]) <= snap and abs(node[1] - point[1]) <= snap:
                return node
        nodes.append(point)
        return point

    drawn = [(a, b) for a, b in ((snapped(p), snapped(q)) for p, q in pairs) if a != b]
    if not drawn:
        return None
    faces = [f for f in polygonize(unary_union([LineString(pair) for pair in drawn])) if f.area >= 100]
    around = [f for f in faces if f.contains(centre) and 400 <= f.area <= 0.5 * page_area]
    if not around:
        return None
    lot = min(around, key=lambda f: f.area)
    # Closed shapes drawn into the lot (a building, a well) belong to the lot, not to its edge: a small convex face
    # that shares at least 40% of its own outline with the lot, and touches no other bounded face, is part of it.
    lot = _with_structures(lot, [f for f in faces if f is not lot])
    lot = lot.buffer(SPIKE_PT, join_style=2).buffer(-2 * SPIKE_PT, join_style=2).buffer(SPIKE_PT, join_style=2)
    if lot.geom_type != "Polygon" or lot.is_empty:
        return None
    lot = Polygon(lot.exterior)
    if not lot.is_valid or not (400 <= lot.area <= 0.5 * page_area):
        return None
    ring = lot.simplify(3.5)
    return ring if ring.geom_type == "Polygon" and 3 <= len(ring.exterior.coords) - 1 <= 40 else None


def _reconstruct(linework: Linework, dimension_lines, centre: Point) -> Polygon | None:
    """The lot as the drawing's own lines enclose it once same-line gaps are bridged. Offered only when two
    neighbouring snapping tolerances give the same shape; otherwise nothing is chosen."""
    usable = [s for s in linework.segments if not s.dashed
              and not any(_on_line(s, line[0], line[2], line[3]) > 0.8 * max(s.length, 0.01) for line in dimension_lines)]
    long_segments = [s for s in usable if s.length >= 15]
    pieces = [s for s in usable if s.length < 15]
    runs = _bridged_runs(long_segments, pieces)
    base = [(s.a, s.b) for s in usable if s.length >= MIN_PIECE_PT] + runs
    page_area = linework.width * linework.height
    shapes = [(snap, _lot_at(base, snap, centre, page_area)) for snap in RECON_SNAPS_PT]
    for (snap, shape), (_, other) in zip(shapes, shapes[1:]):
        if shape is not None and other is not None:
            union = shape.union(other).area
            if union > 0 and shape.intersection(other).area / union >= RECON_AGREEMENT:
                return shape
    return None


def _joined(pairs: list[tuple], snap: float) -> list[LineString]:
    """Lines with their ends snapped together, and with an end that stops just short of (or just past) the side of
    another line joined to it. Corners are drawn that way where a dashed or double line meets a solid one."""
    nodes: list[tuple[float, float]] = []

    def snapped(point):
        for node in nodes:
            if abs(node[0] - point[0]) <= snap and abs(node[1] - point[1]) <= snap:
                return node
        nodes.append(point)
        return point

    drawn = [(a, b) for a, b in ((snapped(p), snapped(q)) for p, q in pairs) if a != b]
    if not drawn:
        return []
    ends = np.array(nodes)
    lines = []
    for a, b in drawn:
        start, step = np.array(a), np.array(b) - np.array(a)
        along = (ends - start) @ step / (step @ step)
        away = np.linalg.norm(ends - (start + np.outer(along, step)), axis=1)
        near = np.nonzero((along > 0) & (along < 1) & (away <= snap))[0]
        lines.append(LineString([a, *(nodes[i] for i in near[np.argsort(along[near])]), b]))
    return lines


def _table_bands(layout: PageLayout | None) -> list[tuple[float, float]]:
    """Heights on the page taken by lot schedules: their cells are closed shapes but never land."""
    bands = []
    for table in (find_tables(layout) if layout else []):
        top = min(w.y0 for c in table.columns for w in c.words)
        bottom = max([r.line.cy for r in table.rows], default=top)
        margin = 3 * max(w.height for c in table.columns for w in c.words)
        bands.append((top - margin, bottom + margin))
    return bands


def _stable_shapes(linework: Linework, dimension_lines, layout) -> list[Polygon]:
    """Outer rings the drawing's lines enclose, kept only when two neighbouring tolerances agree on them."""
    usable = [s for s in linework.segments if not s.dashed
              and not any(_on_line(s, line[0], line[2], line[3]) > 0.8 * max(s.length, 0.01) for line in dimension_lines)]
    long_segments = sorted((s for s in usable if s.length >= 15), key=lambda s: -s.length)[:MAX_OUTLINE_SEGMENTS]
    runs = _bridged_runs(long_segments, [s for s in usable if s.length < 15])
    base = [(s.a, s.b) for s in usable if s.length >= MIN_PIECE_PT][:MAX_OUTLINE_SEGMENTS] + runs
    page_area = linework.width * linework.height
    bands = _table_bands(layout)

    def rings(snap: float) -> list[Polygon]:
        lines = _joined(base, snap)
        found = []
        for face in (polygonize(unary_union(lines)) if lines else []):
            ring = Polygon(face.exterior)
            ring = ring.buffer(-SPIKE_PT, join_style=2).buffer(SPIKE_PT, join_style=2)
            if ring.geom_type != "Polygon" or ring.is_empty:
                continue
            ring = ring.simplify(3.5)
            middle = ring.centroid.y
            if (0.005 * page_area <= ring.area <= 0.5 * page_area and 3 <= len(ring.exterior.coords) - 1 <= 40
                    and not any(low <= middle <= high for low, high in bands)):
                found.append(ring)
        return found

    def same(a: Polygon, b: Polygon) -> bool:
        union = a.union(b).area
        return union > 0 and a.intersection(b).area / union >= RECON_AGREEMENT

    levels = [rings(snap) for snap in RECON_SNAPS_PT]
    stable: list[Polygon] = []
    for level, following in zip(levels, levels[1:]):
        for ring in level:
            if any(same(ring, other) for other in following) and not any(same(ring, kept) for kept in stable):
                stable.append(ring)
    return stable


def _north(linework: Linework, used: set, layout) -> dict:
    result = {"status": "UNAVAILABLE", "reference": "DOCUMENT_RELATIVE", "angle_deg": None, "axis_deg": None,
              "region": None}
    if layout is None:
        return _north_symbol(linework, result)
    marks = [w for row in layout.lines for w in row.words if w.text.strip(".") in ("N", "NORTH", "North")]
    options = []
    for word in marks:
        for index, arrow in enumerate(linework.arrows):
            if index in used:
                continue
            distance = hypot(arrow.tip[0] - word.cx, arrow.tip[1] - word.cy)
            ahead = (word.cx - arrow.tip[0]) * arrow.direction[0] + (word.cy - arrow.tip[1]) * arrow.direction[1]
            # The letter sits just beyond the arrow's tip.
            if distance <= 40 and ahead > 0.7 * distance:
                options.append((distance, arrow, word))
    if options:
        _, arrow, word = min(options, key=lambda o: o[0])
        angle = degrees(atan2(arrow.direction[0], -arrow.direction[1])) % 360
        result.update(status="CANDIDATE", angle_deg=round(angle, 1),
                      region=_region([arrow.tip, (word.x0, word.y0), (word.x1, word.y1)], linework),
                      warning=NORTH_WARNING)
        return result
    return _north_symbol(linework, result)


def _stroke_groups(segments, gap: float) -> list[list[Segment]]:
    """Strokes whose ends touch (within `gap`) belong to one drawn thing."""
    parent = list(range(len(segments)))

    def find(i: int) -> int:
        while parent[i] != i:
            parent[i] = parent[parent[i]]
            i = parent[i]
        return i

    cells: dict[tuple[int, int], list[tuple[int, tuple[float, float]]]] = {}
    for index, segment in enumerate(segments):
        for end in (segment.a, segment.b):
            cells.setdefault((int(end[0] // gap), int(end[1] // gap)), []).append((index, end))
    for (cx, cy), here in cells.items():
        for dx in (-1, 0, 1):
            for dy in (-1, 0, 1):
                for other, q in cells.get((cx + dx, cy + dy), ()):
                    for index, p in here:
                        if index < other and hypot(p[0] - q[0], p[1] - q[1]) <= gap:
                            parent[find(index)] = find(other)
    groups: dict[int, list[Segment]] = {}
    for index, segment in enumerate(segments):
        groups.setdefault(find(index), []).append(segment)
    return list(groups.values())


def _needle(group: list[Segment]):
    """(axis unit vector, centre, length, width) when the strokes form a symmetric, tapered, elongated mark."""
    if len(group) < SYMBOL_MIN_STROKES:
        return None
    points = [(s.a[0] + (s.b[0] - s.a[0]) * t, s.a[1] + (s.b[1] - s.a[1]) * t) for s in group for t in (0, .25, .5, .75, 1)]
    cloud = np.array(points)
    centre = cloud.mean(axis=0)
    values, vectors = np.linalg.eigh(np.cov((cloud - centre).T))
    axis, across = vectors[:, 1], vectors[:, 0]
    along, side = (cloud - centre) @ axis, (cloud - centre) @ across
    length, width = float(along.max() - along.min()), float(side.max() - side.min())
    if not (SYMBOL_LENGTH_PT[0] <= length <= SYMBOL_LENGTH_PT[1]) or width < SYMBOL_MIN_WIDTH_PT:
        return None
    if not (SYMBOL_ASPECT[0] <= length / width <= SYMBOL_ASPECT[1]):
        return None
    side = side - (side.max() + side.min()) / 2
    bins = np.clip(((along - along.min()) / length * 24).astype(int), 0, 23)
    across_bins = np.clip(((side + width / 2) / width * 8).astype(int), 0, 7)
    occupied = set(zip(bins.tolist(), across_bins.tolist()))
    symmetry = sum((i, 7 - j) in occupied for i, j in occupied) / len(occupied)
    spread = np.array([np.ptp(side[bins == k]) if (bins == k).any() else 0.0 for k in range(24)])
    widest = spread.max()
    tapered = spread[:4].mean() <= SYMBOL_MAX_END_WIDTH * widest and spread[-4:].mean() <= SYMBOL_MAX_END_WIDTH * widest
    if symmetry < SYMBOL_MIN_SYMMETRY or not tapered:
        return None
    return axis, centre, length, width


def _north_symbol(linework: Linework, result: dict) -> dict:
    """An isolated needle-like mark: reported as a symbol only. Which end is north is not something it can say."""
    found = [(len(g), g, n) for g in _stroke_groups(list(linework.segments), SYMBOL_JOIN_PT)
             if (n := _needle(g)) is not None]
    if len(found) != 1:  # none, or several look alike: say nothing rather than guess
        return result
    _, group, (axis, centre, length, width) = found[0]
    xs = [p[0] for s in group for p in (s.a, s.b)]
    ys = [p[1] for s in group for p in (s.a, s.b)]
    corners = [(min(xs), min(ys)), (max(xs), max(ys))]
    result.update(status="SYMBOL", axis_deg=round(degrees(atan2(axis[0], -axis[1])) % 180, 1),
                  region=_region(corners, linework), warning=SYMBOL_WARNING)
    return result
