"""Sheet composition: A3 multi-sheet package and A1 consolidated sheets (Work Package 07).

Scales are true architectural scales (1:50, 1:100, 1:200, 1:250, 1:500). A view is never stretched: each one is
placed at its chosen scale and extra space is distributed as spacing. When the drawings do not fit legibly on a
sheet at an acceptable scale (``MIN_SCALE``), additional sheets are generated instead of shrinking them.
The title block carries the drawing metadata, the authoritative geometry revision and hash, the status and
UNSIGNED review fields: no architect, engineer or council approval is ever stated.
"""
from __future__ import annotations

from dataclasses import dataclass

from app.drawings import views as V
from app.drawings.model import Line, Placed, Poly, Sheet, Text, View
from app.drawings.text import width as text_width

SHEETS = {"A1": (841.0, 594.0), "A3": (420.0, 297.0)}
MARGIN = {"A1": (25.0, 10.0), "A3": (20.0, 10.0)}  # (binding edge, other edges)
TITLE_W = {"A1": 140.0, "A3": 82.0}
PREFERRED = {"SITE": (200, 250, 500), "PLAN": (100, 200), "ELEVATION": (100, 200), "SECTION": (100, 200),
             "STAIR": (50, 100), "ROOF": (100, 200)}
STATUS = "PRELIMINARY CONCEPT — NOT FOR CONSTRUCTION"
REVIEW = ("Professional review required. Regulatory checks use the evidence listed; no architect, engineer or "
          "council approval is given or implied.")
VIEW_TITLE_MM = 9.0
GAP = 12.0


@dataclass
class Project:
    name: str
    reference: str
    date: str
    revision: int
    geometry_hash: str
    plan_id: str
    synthetic_evidence: bool


# ------------------------------------------------------------------------------------------------ view building
def _size_mm(view: View) -> tuple[float, float]:
    x0, y0, x1, y1 = view.bounds()
    k = 1.0 if view.paper else 1000.0 / view.scale
    return (x1 - x0) * k, (y1 - y0) * k + VIEW_TITLE_MM


def build_at(builder, kind: str, area: tuple[float, float], min_scale: int | None = None):
    """Build a view at the largest preferred scale that fits `area` (paper mm); None if none fits."""
    for scale in PREFERRED[kind]:
        if min_scale and scale > min_scale:
            break
        v = builder(scale)
        w, h = _size_mm(v)
        if w <= area[0] + 1e-6 and h <= area[1] + 1e-6:
            return v
    return None


def table_view(key: str, title: str, header: list[str], rows: list[list[str]], size: float = 2.2) -> View:
    view = View(key, title, "TABLE", 1, paper=True)
    pad = 1.6
    cols = [max(text_width(str(r[i]), size) for r in [header] + rows) + 2 * pad for i in range(len(header))]
    rh = size * 1.9
    total_w = sum(cols)
    y = 0.0
    for r_i, row in enumerate([header] + rows):
        x = 0.0
        for c_i, cell in enumerate(row):
            view.add(Text((x + pad, y - rh / 2), str(cell), size, "A-ANNO-SCHD", "start", "middle", bold=r_i == 0))
            x += cols[c_i]
        y -= rh
        view.add(Line((0.0, y), (total_w, y), "A-ANNO-SCHD", weight=0.25 if r_i == 0 else 0.1))
    view.add(Poly(((0.0, 0.0), (total_w, 0.0), (total_w, y), (0.0, y)), "A-ANNO-SCHD", fill=None, weight=0.25))
    x = 0.0
    for c in cols[:-1]:
        x += c
        view.add(Line((x, 0.0), (x, y), "A-ANNO-SCHD", weight=0.1))
    view.table = (header, rows, size)
    return view


MIN_TABLE_ROWS = 4


def _split_table(v: View, rects, area_w, area_h):
    """Largest leading part of a long table that fits a free rectangle, and the continuation (header repeated)."""
    header, rows, size = v.table
    for n in range(len(rows) - 1, MIN_TABLE_ROWS - 1, -1):
        head = table_view(v.key, v.title, header, rows[:n], size)
        w, h = _size_mm(head)
        spot = _spot(rects, w, h, area_w, area_h)
        if spot is not None:
            rest = table_view(v.key + "-cont", v.title.split(" — ")[0] + " — continued", header, rows[n:], size)
            return head, spot, rest
    return None


def notes_view(key: str, title: str, lines: list[str], width_mm: float, size: float = 2.3) -> View:
    view = View(key, title, "NOTES", 1, paper=True)
    y = 0.0
    for line in lines:
        words, cur = line.split(), ""
        for w in words:
            trial = (cur + " " + w).strip()
            if text_width(trial, size) > width_mm and cur:
                view.add(Text((0.0, y), cur, size, "A-ANNO-TEXT", "start", "top"))
                y -= size * 1.45
                cur = w
            else:
                cur = trial
        if cur:
            view.add(Text((0.0, y), cur, size, "A-ANNO-TEXT", "start", "top"))
            y -= size * 1.45
        y -= size * 0.5
    view.add(Line((0.0, y), (width_mm, y), "A-ANNO-TEXT", weight=0.0))  # bounds anchor (zero-weight)
    return view


def schedules(doc: dict) -> list[View]:
    a = doc["areas"]
    rows = [[f"Level {f['level']}", f"{f['grossM2']:.2f}", f"{f['netUsableM2']:.2f}", f"{f['circulationM2']:.2f}",
             f"{f['stairM2']:.2f}", f"{f['wallM2']:.2f}"] for f in a["perFloor"]]
    rows.append(["Total", f"{a['grossFloorAreaM2']:.2f}", f"{a['netUsableM2']:.2f}", f"{a['circulationM2']:.2f}",
                 f"{a['stairM2']:.2f}", f"{a['wallM2']:.2f}"])
    ground = min((lv["level"] for lv in doc["levels"]), default=0)   # one court counted once, not once per level
    voids = sum(v["areaM2"] for v in doc.get("voids", []) if v["kind"] == "COURTYARD" and v["level"] == ground)
    out = [table_view("sched-area", "Area schedule (m²)", ["Floor", "Gross", "Net usable", "Circulation", "Stair", "Walls"], rows)]
    calc = [["Land area", f"{a['landAreaM2']:.2f} m²" if a["landAreaM2"] else "not established"],
            ["Footprint (coverage basis)", f"{a['regulatoryCoverageAreaM2']:.2f} m²"],
            ["Coverage", f"{a['coveragePercent']:.2f} %" if a["coveragePercent"] is not None else "—"],
            ["Gross floor area (FAR basis)", f"{a['regulatoryFarAreaM2']:.2f} m²"],
            ["Floor area ratio", f"{a['floorAreaRatio']:.3f}" if a["floorAreaRatio"] is not None else "—"],
            ["Open courtyard (not floor area)", f"{voids:.2f} m²"],
            ["Regulatory area definition", "reviewed" if a["regulatoryAreaDefinitionReviewed"] else "NOT REVIEWED"]]
    out.append(table_view("sched-calc", "Coverage and FAR calculation", ["Item", "Value"], calc))
    rooms = []
    for f in doc["floors"]:
        for s in sorted(f["spaces"], key=lambda s: s["code"]):
            rooms.append([s["code"], s["name"], f"L{f['level']}", s["category"].title(), f"{s['polygonAreaM2']:.2f}"])
    out.append(table_view("sched-room", "Room schedule (centreline areas, m²)", ["Code", "Space", "Level", "Kind", "Area"], rooms))
    doors: dict[str, list] = {}
    windows: dict[str, list] = {}
    for f in doc["floors"]:
        walls = {w["id"]: w for w in f["walls"]}
        for o in f["openings"]:
            key = o["typeMark"]
            tgt = doors if o["kind"] == "door" else windows
            if key not in tgt:
                tgt[key] = [key, f"{o['widthM'] * 1000:.0f}", f"{o['heightM'] * 1000:.0f}", f"{o['sillM'] * 1000:.0f}",
                            walls[o["wallId"]]["kind"].title(), 0]
            tgt[key][5] += 1
    out.append(table_view("sched-door", "Door schedule", ["Mark", "Width", "Height", "Sill", "Wall", "Qty"],
                          [list(map(str, r)) for r in sorted(doors.values(), key=lambda r: int(r[0][1:]))]))
    out.append(table_view("sched-window", "Window schedule", ["Mark", "Width", "Height", "Sill", "Wall", "Qty"],
                          [list(map(str, r)) for r in sorted(windows.values(), key=lambda r: int(r[0][1:]))]))
    if doc.get("stairs"):
        out.append(table_view("sched-stair", "Staircase schedule",
                              ["Stair", "Type", "Levels", "Risers", "Riser", "Going", "Width", "Headroom"],
                              [[st["id"][-8:], st["type"].replace("_", "-").lower(), f"{st['fromLevel']}→{st['toLevel']}",
                                str(st["riserCount"]), f"{st['riserHeightM'] * 1000:.0f}", f"{st['goingM'] * 1000:.0f}",
                                f"{st['widthM'] * 1000:.0f}", f"{st['headroomM'] * 1000:.0f}" if st.get("headroomM") else "open"]
                               for st in doc["stairs"]]))
    return out


def evidence_view(evidence: dict | None, width_mm: float) -> View:
    """Per-rule validation evidence (captain-regulation-validation/3) for the exact geometry revision drawn."""
    if not evidence or not evidence.get("checks"):
        return notes_view("evidence", "Regulation evidence summary",
                          ["No per-rule regulation validation report was supplied with this drawing package. "
                           "Regulatory compliance is NOT established."], width_mm)

    def num(v):
        return "—" if v is None else f"{v:g}"

    rows = []
    for c in evidence["checks"]:
        rule = f"{c.get('ruleId') or '—'}" + (f" v{c['ruleVersion']}" if c.get("ruleVersion") else "")
        source = f"{c.get('sourceDocument') or '—'}" + (f" p.{c['sourcePage']}" if c.get("sourcePage") else "")
        limit = f"{c.get('operator') or ''} {num(c.get('limit'))} {c.get('unit') or ''}".strip()
        rows.append([c.get("category", ""), c.get("scope", ""), c.get("outcome", ""), num(c.get("measured")), limit, rule,
                     "SYNTHETIC" if c.get("synthetic") else ("reviewed" if c.get("ruleId") else "—"), source,
                     (c.get("note") or c.get("basis") or "")[:60]])
    counts = evidence.get("counts", {})
    title = (f"Regulation evidence (per rule) — overall {evidence.get('overall', '?')} · "
             + ", ".join(f"{k} {v}" for k, v in sorted(counts.items()) if v))
    if evidence.get("syntheticEvidence"):
        title += " · SYNTHETIC TEST RULES, NOT REGULATIONS"
    return table_view("evidence", title, ["Category", "Scope", "Outcome", "Measured", "Limit", "Rule", "Evidence", "Source", "Basis"],
                      rows, size=1.9)


def assumptions_lines(doc: dict) -> list[str]:
    p = doc["provenance"]
    lines = [
        "Design defaults used: " + (", ".join(p["designDefaultsUsed"]) or "none") + ". Defaults are concept-design "
        "values, not statutory requirements.",
        f"Wall thicknesses, opening sizes, furniture and stair dimensions are concept-design defaults "
        f"({p.get('algorithmVersion') or 'unknown engine'}).",
        "No structural, foundation, reinforcement, drainage, services or material specification is provided.",
        f"Boundary provenance: {(doc.get('site') or {}).get('boundaryProvenance', 'not supplied')}.",
    ]
    if p["warnings"]:
        lines.append("Geometry warnings: " + ", ".join(p["warnings"]) + ".")
    for st in doc.get("stairs", []):
        lines += st["assumptions"][:1]
    return lines


# ------------------------------------------------------------------------------------------------ sheets
def _frame(sheet: Sheet, project: Project, scales: str, number: str, title: str):
    W, H = sheet.width_mm, sheet.height_mm
    bind, m = MARGIN[sheet.size]
    tw = TITLE_W[sheet.size]
    it = sheet.items
    it.append(Poly(((bind, m), (W - m, m), (W - m, H - m), (bind, H - m)), "A-ANNO-TTLB", fill=None, weight=0.7))
    x0 = W - m - tw
    it.append(Line((x0, m), (x0, H - m), "A-ANNO-TTLB", weight=0.5))
    big = 4.2 if sheet.size == "A1" else 3.0
    small = 2.6 if sheet.size == "A1" else 2.0
    fields = [
        ("PROJECT", project.name), ("DRAWING", title), ("DRAWING NO.", number), ("REVISION", f"R{project.revision}"),
        ("DATE", project.date), ("SCALE", scales), ("SHEET", f"{sheet.size} {W:.0f} × {H:.0f} mm"),
        ("PROJECT REF.", project.reference), ("PLAN", project.plan_id[:18]),
        ("GEOMETRY REV.", f"{project.revision} · {project.geometry_hash[:23]}"),
        ("STATUS", STATUS),
    ]
    row = (big + small) * 1.7
    y = m + row * len(fields) + 4
    for label, value in fields:
        it.append(Line((x0, y), (W - m, y), "A-ANNO-TTLB", weight=0.18))
        it.append(Text((x0 + 2, y - small * 1.2), label, small * 0.8, "A-ANNO-TTLB", "start", "middle"))
        it.append(Text((x0 + 2, y - small * 1.2 - big * 1.25), _fit(value, tw - 4, big if label != "STATUS" else small),
                       big if label not in ("STATUS", "GEOMETRY REV.", "PLAN") else small, "A-ANNO-TTLB", "start", "middle",
                       bold=label in ("DRAWING", "DRAWING NO.")))
        y -= row
    # unsigned professional review fields
    rf = H - m - 6
    it.append(Text((x0 + 2, rf), "PROFESSIONAL REVIEW (UNSIGNED)", small, "A-ANNO-TTLB", "start", "middle", bold=True))
    for i, label in enumerate(("Architect: ____________________  Date: ________",
                               "Engineer: ____________________  Date: ________",
                               "Local authority approval: NOT GIVEN")):
        it.append(Text((x0 + 2, rf - (i + 1) * small * 2.2), label, small, "A-ANNO-TTLB", "start", "middle"))
    notes_top = rf - 4 * small * 2.2 - 2
    for i, line in enumerate(_wrap(REVIEW + (" Regulatory evidence is SYNTHETIC test data." if project.synthetic_evidence else ""),
                                   tw - 4, small)):
        it.append(Text((x0 + 2, notes_top - i * small * 1.4), line, small, "A-ANNO-TTLB", "start", "middle"))
    return x0


def _fit(value: str, width_mm: float, size: float) -> str:
    while value and text_width(value, size) > width_mm:
        value = value[:-2] + "…"
    return value


def _wrap(text: str, width_mm: float, size: float) -> list[str]:
    out, cur = [], ""
    for w in text.split():
        trial = (cur + " " + w).strip()
        if text_width(trial, size) > width_mm and cur:
            out.append(cur)
            cur = w
        else:
            cur = trial
    return out + ([cur] if cur else [])


def _scale_bar(sheet: Sheet, x: float, y: float, scale: int):
    seg_m = 1.0 if scale <= 100 else 5.0 if scale <= 250 else 10.0
    seg = seg_m * 1000 / scale
    for i in range(5):
        sheet.items.append(Poly(((x + i * seg, y), (x + (i + 1) * seg, y), (x + (i + 1) * seg, y + 1.2), (x + i * seg, y + 1.2)),
                                "A-ANNO-SYMB", fill="poche" if i % 2 == 0 else "white", weight=0.13))
    sheet.items.append(Text((x, y - 1.6), "0", 1.8, "A-ANNO-SYMB", "middle", "top"))
    sheet.items.append(Text((x + 5 * seg, y - 1.6), f"{5 * seg_m:g} m", 1.8, "A-ANNO-SYMB", "middle", "top"))


def _place(sheet: Sheet, view: View, x: float, y_top: float):
    """Place a view with its title below; (x, y_top) = top-left of the view's paper box."""
    vx0, vy0, vx1, vy1 = view.bounds()
    k = 1.0 if view.paper else 1000.0 / view.scale
    h = (vy1 - vy0) * k
    y0 = y_top - h
    sheet.views.append(Placed(view, x, y0, (vx0, vy0)))
    ty = y0 - 4.0
    label = view.title + ("" if view.paper else f"  ·  1:{view.scale}") + (f"  ·  {view.subtitle}" if view.subtitle else "")
    sheet.items.append(Text((x, ty), label, 3.0 if sheet.size == "A1" else 2.6, "A-ANNO-TEXT", "start", "middle", bold=True))
    sheet.items.append(Line((x, ty - 2.2), (x + min((vx1 - vx0) * k, text_width(label, 3.0) + 10), ty - 2.2), "A-ANNO-TEXT", weight=0.35))
    if not view.paper:
        _scale_bar(sheet, x + text_width(label, 3.0) + 14, ty - 0.6, view.scale)


def _fits(rects, x, y, w, h, area_w, area_h) -> bool:
    if x + w > area_w + 1e-6 or y + h > area_h + 1e-6:
        return False
    return all(x + w + GAP <= rx or rx + rw + GAP <= x or y + h + GAP <= ry or ry + rh + GAP <= y for rx, ry, rw, rh in rects)


def _spot(rects, w, h, area_w, area_h):
    """Top-most, then left-most free position (y measured down from the top of the drawing area)."""
    xs = {0.0} | {rx + rw + GAP for rx, _, rw, _ in rects}
    ys = {0.0} | {ry + rh + GAP for _, ry, _, rh in rects}
    for y in sorted(ys):
        for x in sorted(xs):
            if _fits(rects, x, y, w, h, area_w, area_h):
                return x, y
    return None


def _layout(views: list[View], area_w: float, area_h: float):
    """Place as many of `views` as fit one sheet area, splitting a long table when that is what lets it fit.

    Returns ``(placements, leftover, used_area)`` where a placement is ``(view, x, y, w, h)``. Positions only: a
    view's scale is never changed to make it fit.
    """
    placements: list[tuple[View, float, float, float, float]] = []
    rects: list[tuple[float, float, float, float]] = []
    leftover: list[View] = []
    queue = list(views)
    while queue:
        v = queue.pop(0)
        w, h = _size_mm(v)
        if (w > area_w or h > area_h) and not v.table:
            raise ValueError(f"view {v.key} cannot fit the sheet at 1:{v.scale}")
        spot = _spot(rects, w, h, area_w, area_h) if w <= area_w and h <= area_h else None
        if spot is None and v.table and len(v.table[1]) > MIN_TABLE_ROWS:
            split = _split_table(v, rects, area_w, area_h)
            if split is not None:
                v, spot, continuation = split
                w, h = _size_mm(v)
                queue.insert(0, continuation)
        if spot is None:
            leftover.append(v)
            continue
        rects.append((spot[0], spot[1], w, h))
        placements.append((v, spot[0], spot[1], w, h))
    return placements, leftover, sum(w * h for _, _, _, w, h in placements)


# A final sheet below this share of the drawing area reads as a leftovers page; above it, as a sheet of its own.
SPARSE_SHEET = 0.30
# How full an earlier sheet must stay once something is moved off it.
DENSE_ENOUGH = 0.45


def _balance(groups: list[list[View]], area_w: float, area_h: float) -> list[list[View]]:
    """Move whole views onto a sparse last sheet so the package does not end on a nearly empty page.

    Only positions change: no view is rescaled, nothing is dropped, and a move is kept only when the sheet it came
    from still reads as a full sheet.
    """
    area = area_w * area_h
    while len(groups) > 1:
        last_used = _layout(groups[-1], area_w, area_h)[2]
        if last_used / area >= SPARSE_SHEET:
            break
        moved = False
        for candidate in sorted(groups[-2], key=lambda v: -(_size_mm(v)[0] * _size_mm(v)[1])):
            remaining = [v for v in groups[-2] if v is not candidate]
            trial = [candidate, *groups[-1]]
            placed, left, used = _layout(trial, area_w, area_h)
            if left or len(placed) != len(trial):
                continue
            kept_placed, kept_left, kept_used = _layout(remaining, area_w, area_h)
            if kept_left or len(kept_placed) != len(remaining) or (remaining and kept_used / area < DENSE_ENOUGH):
                continue
            groups[-2], groups[-1] = remaining, trial
            moved = True
            break
        if not moved:
            break
        if not groups[-2]:
            groups.pop(-2)
    return groups


def pack(views: list[View], size: str, number_prefix: str, title: str, project: Project) -> list[Sheet]:
    """Pack views onto as few sheets of `size` as read well. Every view keeps its true scale; only its position is
    chosen (top-most, left-most free rectangle), so smaller views and schedules fill the space beside larger ones.
    When the last sheet would carry only leftovers, whole views move onto it from the sheet before (`_balance`)."""
    W, H = SHEETS[size]
    bind, m = MARGIN[size]
    area_w = W - m - TITLE_W[size] - bind - 2 * 6
    area_h = H - 2 * m - 2 * 6

    groups: list[list[View]] = []
    pending = list(views)
    while pending:
        placed, leftover, _ = _layout(pending, area_w, area_h)
        if not placed:
            raise ValueError("no view fits the sheet")
        groups.append([v for v, *_ in placed])
        pending = leftover
    groups = _balance(groups, area_w, area_h)

    sheets: list[Sheet] = []
    for index, group in enumerate(groups):
        sheet = Sheet(f"{number_prefix}{index + 1:02d}", title, size, W, H)
        placed, leftover, _ = _layout(group, area_w, area_h)
        if leftover:  # a balanced group must always fit; fall back to its own sheet rather than drop anything
            groups.append(leftover)
        for v, x, y, _w, _h in placed:
            _place(sheet, v, bind + 6 + x, H - m - 6 - y)
        sheet.scales = " · ".join(f"1:{s}" for s in sorted({pv.view.scale for pv in sheet.views if not pv.view.paper})) or "NTS"
        sheets.append(sheet)
    return sheets


def compose(doc: dict, project: Project, evidence: dict | None = None) -> dict[str, list[Sheet]]:
    """Both packages from one set of views: {'A3': [...], 'A1': [...]}."""
    out: dict[str, list[Sheet]] = {}
    for size in ("A3", "A1"):
        W, H = SHEETS[size]
        bind, m = MARGIN[size]
        area = (W - m - TITLE_W[size] - bind - 12, H - 2 * m - 12)
        site = build_at(lambda s: V.site_view(doc, s), "SITE", area)
        plans = [build_at(lambda s, lv=f["level"]: V.plan_view(doc, lv, s), "PLAN", area) for f in sorted(doc["floors"], key=lambda f: f["level"])]
        elev_scale = 100 if size == "A1" else _common_scale(lambda s: V.elevation_views(doc, s), "ELEVATION", (area[0], area[1] / 2 - GAP))
        elevs = V.elevation_views(doc, elev_scale)
        sects = V.section_views(doc, elev_scale)
        stairs = V.stair_detail_views(doc, 50)
        roof = build_at(lambda s: V.roof_view(doc, s), "ROOF", area)
        tables = schedules(doc)
        notes = [evidence_view(evidence, 160 if size == "A1" else 150),
                 notes_view("assumptions", "Design assumptions", assumptions_lines(doc), 160 if size == "A1" else 150),
                 notes_view("review", "Professional review notes",
                            [REVIEW, "Drawings are generated from geometry revision " + f"{project.revision} ({project.geometry_hash}).",
                             "Dimensions are millimetres unless stated; levels are metres above an assumed ground datum."],
                            160 if size == "A1" else 150)]
        drawings = [v for v in [site, *plans, *elevs, *sects, *stairs, roof] if v is not None]
        missing = [v for v in [site, *plans, roof] if v is None]
        if missing:
            raise ValueError("a drawing does not fit the sheet at any acceptable scale")
        if size == "A3":
            sheets = []
            sheets += pack([site], "A3", "A-1", "Site plan", project)
            for p in plans:
                sheets += pack([p], "A3", f"A-2{p.level}", p.title, project)
            sheets += pack(elevs, "A3", "A-3", "Elevations", project)
            sheets += pack(sects + stairs, "A3", "A-4", "Sections and staircase details", project)
            sheets += pack([roof], "A3", "A-5", "Roof plan", project)
            sheets += pack(tables, "A3", "A-6", "Schedules", project)
            sheets += pack(notes, "A3", "A-7", "Regulation evidence, assumptions and review notes", project)
            for i, sh in enumerate(sheets):
                sh.number = f"A-{i + 1:03d}"
            index = [[sh.number, sh.title] for sh in sheets]
            cover = pack([table_view("index", "Drawing index", ["Drawing no.", "Title"], [["A-000", "Cover and drawing index"]] + index),
                          notes_view("cover-notes", "Project", [project.name, f"Reference {project.reference}", STATUS, REVIEW], 150)],
                         "A3", "A-000", "Cover and drawing index", project)
            cover[0].number = "A-000"
            sheets = cover + sheets
        else:
            big_first = sorted(drawings, key=lambda v: -(_size_mm(v)[0] * _size_mm(v)[1]))
            fillers = sorted(tables + notes, key=lambda v: -(_size_mm(v)[0] * _size_mm(v)[1]))
            sheets = pack(big_first + fillers, "A1", "A1-", "Consolidated architectural drawings", project)
            for i, sh in enumerate(sheets):
                sh.number = f"A1-{i + 1:02d}"
                if len(sheets) > 1:
                    sh.title = f"Consolidated architectural drawings ({i + 1} of {len(sheets)})"
        for sh in sheets:
            _frame(sh, project, sh.scales, sh.number, sh.title)
        out[size] = sheets
    return out


def _common_scale(builder, kind, area):
    for scale in PREFERRED[kind]:
        if all(_size_mm(v)[0] <= area[0] and _size_mm(v)[1] <= area[1] for v in builder(scale)):
            return scale
    return PREFERRED[kind][-1]
