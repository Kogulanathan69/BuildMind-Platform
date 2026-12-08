"""Phase 3 drawing corrections: section glazing, collision-aware dimensions, stacked DXF room labels, PDF north reference."""
import re

import pytest
from shapely.geometry import LineString

from app.drawings.dxf import views_dxf
from app.drawings.model import Line, Text
from app.drawings.views import along, section_views, wall_line
from tests.v3.test_drawings_v3 import docs  # noqa: F401  (fixture)


def _sectioned_windows(doc, cut):
    """Independent of the renderer: windows whose wall the section line crosses at that level."""
    found = []
    for f in doc["floors"]:
        xs = [p[0] for w in f["walls"] for p in wall_line(w)]
        ys = [p[1] for w in f["walls"] for p in wall_line(w)]
        if cut["axis"] == "X":
            cl = LineString([(min(xs) - 1, cut["atM"]), (max(xs) + 1, cut["atM"])])
        else:
            cl = LineString([(cut["atM"], min(ys) - 1), (cut["atM"], max(ys) + 1)])
        walls = {w["id"]: w for w in f["walls"]}
        for o in f["openings"]:
            w = walls.get(o["wallId"])
            if w is None or o["kind"] != "window":
                continue
            a, b = along(w, o["offsetM"]), along(w, o["offsetM"] + o["widthM"])
            if LineString([a, b]).buffer(w["thicknessM"]).intersects(cl):
                found.append((f["level"], o))
    return found


@pytest.mark.parametrize("key", ["L", "two"])
def test_sectioned_windows_show_sill_head_and_glazing(docs, key):  # noqa: F811
    doc = docs[key]
    checked = 0
    for view in section_views(doc, 100):
        cut = next(c for c in doc["sectionCuts"] if f"section-{c['id']}" == view.key)
        windows = _sectioned_windows(doc, cut)
        glaz = [i for i in view.items if isinstance(i, Line) and i.layer == "A-GLAZ"]
        for level, o in windows:
            z0 = next(l for l in doc["levels"] if l["level"] == level)
            base = z0["finishedFloorLevelM"]
            zs = {round(i.a[1], 3) for i in glaz if abs(i.a[1] - i.b[1]) < 1e-9}
            assert round(base + o["sillM"], 3) in zs, f"sill line missing for {o['typeMark']} in {view.key}"
            assert round(base + o["sillM"] + o["heightM"], 3) in zs, f"head line missing for {o['typeMark']} in {view.key}"
            assert any(abs(i.a[0] - i.b[0]) < 1e-9 for i in glaz), "glazing (vertical glass line) missing"
            checked += 1
    assert checked > 0, "fixture must contain at least one sectioned window"


# ------------------------------------------------------------------ dimension labels vs each other and vs section cut lines
from shapely.geometry import box as _box  # noqa: E402

from app.drawings.text import width as text_width  # noqa: E402
from app.drawings.views import plan_view  # noqa: E402


def _dim_boxes(view):
    out = []
    for i in view.items:
        if isinstance(i, Text) and i.layer == "A-ANNO-DIMS":
            w = text_width(i.text, i.size_mm) * view.mm
            h = i.size_mm * view.mm
            vertical = abs(i.rotation - 90.0) < 1e-6
            bw, bh = (h, w) if vertical else (w, h)
            x0 = i.pos[0] - bw / 2
            if i.valign == "top":
                y0, y1 = i.pos[1] - bh, i.pos[1]
            elif i.valign == "base":
                y0, y1 = i.pos[1], i.pos[1] + bh
            else:
                y0, y1 = i.pos[1] - bh / 2, i.pos[1] + bh / 2
            if vertical:  # rotated text: its valign acts across x
                if i.valign == "top":
                    x0 = i.pos[0]
                elif i.valign == "base":
                    x0 = i.pos[0] - bw
                y0, y1 = i.pos[1] - bh / 2, i.pos[1] + bh / 2
            out.append((i.text, _box(x0, y0, x0 + bw, y1)))
    return out


@pytest.mark.parametrize("key", ["L", "two"])
def test_dimension_labels_never_overlap_each_other(docs, key):  # noqa: F811
    doc = docs[key]
    for f in doc["floors"]:
        view = plan_view(doc, f["level"], 100)
        boxes = _dim_boxes(view)
        for n, (ta, a) in enumerate(boxes):
            for tb, b in boxes[n + 1:]:
                assert not a.intersection(b).area > 1e-9, f"dimension labels {ta!r} and {tb!r} overlap on level {f['level']}"


@pytest.mark.parametrize("key", ["L", "two"])
def test_section_cut_lines_do_not_cross_dimension_labels(docs, key):  # noqa: F811
    doc = docs[key]
    for f in doc["floors"]:
        view = plan_view(doc, f["level"], 100)
        boxes = _dim_boxes(view)
        for i in view.items:
            if isinstance(i, Line) and i.layer == "A-SECT":
                seg = LineString([i.a, i.b])
                for text, b in boxes:
                    assert not seg.intersects(b), f"section cut line crosses dimension label {text!r} on level {f['level']}"


# ------------------------------------------------------------------ north arrow: from the plan revision, labelled grid north
from app.drawings.views import site_view  # noqa: E402


def _north_texts(view):
    return [i.text for i in view.items if isinstance(i, Text) and "NORTH" in i.text.upper()]


@pytest.mark.parametrize("bearing", [0.0, 37.5])
def test_north_arrow_uses_the_plan_revision_bearing_and_says_grid_north_not_true_north(docs, bearing):  # noqa: F811
    import copy

    doc = copy.deepcopy(docs["L"])
    doc["site"]["northBearingDeg"] = bearing
    doc["site"]["northReference"] = "GRID"
    texts = _north_texts(site_view(doc, 200))
    assert any(f"GRID NORTH {bearing:.1f}" in t for t in texts), texts
    assert any("NOT TRUE NORTH" in t.upper() for t in texts), texts


def test_north_is_not_invented_when_the_revision_has_none(docs):  # noqa: F811
    import copy

    doc = copy.deepcopy(docs["L"])
    doc["site"]["northBearingDeg"] = None
    texts = " ".join(_north_texts(site_view(doc, 200)))
    assert "NOT ESTABLISHED" in texts.upper() or "NORTH NOT" in texts.upper()
    assert "GRID NORTH" not in texts.upper()
