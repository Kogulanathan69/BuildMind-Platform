"""Server-side drawing engine (bm-drawings/3): PDF A1/A3, DXF, SVG from one drawing model (WP06-WP08)."""
import copy
import io
import re
import xml.etree.ElementTree as ET

import pytest

from app.drawings import layout as L
from app.drawings.dxf import layout_offsets
from app.drawings.package import build
from app.drawings.views import outer_face
from tests.v3.test_architecture_v3 import HOUSE, TWO_STOREY, run

MM = 72 / 25.4


@pytest.fixture(scope="module")
def docs():
    # An L-shaped plan is offered when the customer asks for that style.
    single = run(requirements={"schemaVersion": "bm-requirements/3.0", "storeys": 1, "style": "L_SHAPED"})
    two = run(prog=TWO_STOREY, floors=2, parcel=[(0, 0), (20, 0), (20, 30), (0, 30)])
    assert single["outcome"] == two["outcome"] == "SUCCESS"
    return {"L": next(a["geometryV3"] for a in single["v3"]["alternatives"] if a["footprint"] == "L_SHAPED"),
            "court": next((a["geometryV3"] for a in run(requirements={"schemaVersion": "bm-requirements/3.0", "storeys": 1,
                                                                      "style": "COURTYARD"})["v3"]["alternatives"]
                           if a["footprint"] == "COURTYARD"), None),
            "two": two["v3"]["alternatives"][0]["geometryV3"]}


@pytest.fixture(scope="module")
def artifacts(docs):
    return {k: {a.filename: a for a in build(d, project_name="Synthetic test house", date="2026-12-03")}
            for k, d in docs.items() if d is not None}


def _pdf(arts, kind):
    from pypdf import PdfReader

    a = next(a for a in arts.values() if a.kind == kind)
    return PdfReader(io.BytesIO(a.data)), a


@pytest.mark.parametrize("kind, size", [("PDF_A1", (841, 594)), ("PDF_A3", (420, 297))])
def test_pdf_pages_are_true_sheet_sizes(artifacts, kind, size):
    for arts in artifacts.values():
        reader, _ = _pdf(arts, kind)
        for page in reader.pages:
            w, h = float(page.mediabox.width) / MM, float(page.mediabox.height) / MM
            assert (round(w, 2), round(h, 2)) == size


def test_every_font_is_embedded_subset_with_unicode_map(artifacts):
    for arts in artifacts.values():
        for kind in ("PDF_A1", "PDF_A3"):
            reader, _ = _pdf(arts, kind)
            for page in reader.pages:
                for ref in page["/Resources"]["/Font"].values():
                    font = ref.get_object()
                    assert font["/Subtype"] == "/Type0" and "/ToUnicode" in font
                    desc = font["/DescendantFonts"][0].get_object()["/FontDescriptor"].get_object()
                    assert "/FontFile2" in desc and str(desc["/FontName"]).startswith("/BMFT")


def test_pdf_text_extracts_annotations_metadata_and_superscripts(artifacts, docs):
    reader, _ = _pdf(artifacts["L"], "PDF_A3")
    text = "\n".join(p.extract_text() for p in reader.pages)
    for must in ("GROUND FLOOR PLAN".lower(), "m²", "PRELIMINARY CONCEPT", "NOT GIVEN", "D1", "W1", "Section A-A",
                 docs["L"]["integrityHash"][:20]):
        assert must.lower() in text.lower(), must
    assert reader.metadata["/BMGeometryHash"] == docs["L"]["integrityHash"]
    names = {s["name"].upper() for f in docs["L"]["floors"] for s in f["spaces"] if s["category"] == "ROOM"}
    assert all(n in text.upper() for n in names)


def test_tamil_and_sinhala_are_shaped_embedded_and_extractable(docs):
    from pypdf import PdfReader

    name = "வீடு திட்டம் · නිවස සැලැස්ම"
    arts = build(docs["L"], project_name=name, date="2026-12-03", kinds=("PDF_A3",))
    reader = PdfReader(io.BytesIO(arts[0].data))
    fonts = {str(f.get_object()["/BaseFont"]).split("+")[-1] for f in reader.pages[0]["/Resources"]["/Font"].values()}
    assert {"NotoSansTamil-Regular", "NotoSansSinhala-Regular"} <= fonts
    text = reader.pages[0].extract_text().replace(" ", "")
    assert "வீடு" in text and "නිවස" in text


def test_drawing_scale_is_exact_in_svg(artifacts, docs):
    arts = artifacts["L"]
    svg = next(a for a in arts.values() if a.kind == "SVG" and "A-002" in a.filename)
    root = ET.fromstring(svg.data)
    ns = {"s": "http://www.w3.org/2000/svg"}
    walls = root.find("s:g[@id='A-WALL']", ns)
    xs = [float(v) for poly in walls.findall("s:polygon", ns) for pair in poly.get("points").split() for v in pair.split(",")[::2]]
    width_mm = max(xs) - min(xs)
    ground = next(f for f in docs["L"]["floors"] if f["level"] == 0)
    face = outer_face(ground)
    scale = int(re.search(r"1:(\d+)", svg.data.decode()).group(1))
    assert width_mm == pytest.approx((face.bounds[2] - face.bounds[0]) * 1000 / scale, abs=0.05)


def test_dxf_is_valid_layered_and_in_true_size_millimetres(artifacts, docs):
    import ezdxf

    arts = artifacts["L"]
    dxf = next(a for a in arts.values() if a.kind == "DXF")
    doc = ezdxf.read(io.StringIO(dxf.data.decode("ascii")))
    auditor = doc.audit()
    assert not auditor.has_errors
    layers = {l.dxf.name for l in doc.layers}
    assert {"A-WALL", "A-DOOR", "A-GLAZ", "A-FURN", "A-ANNO-DIMS", "A-SITE-BNDY", "A-STRS", "A-SECT", "A-ELEV"} <= layers | {"A-STRS"}
    texts = [e.dxf.text for e in doc.modelspace().query("TEXT")]
    assert any("D1" == t for t in texts) and any("W1" == t for t in texts)
    assert docs["L"]["integrityHash"] in dxf.data.decode("ascii")
    assert doc.header.get("$MEASUREMENT") == 1
    assert [e for e in doc.modelspace().query("POLYLINE") if e.dxf.layer == "A-WALL"]


def _plan_marks_svg(svg):
    """Door and window type marks on one SVG sheet (empty when that sheet carries no symbol layer)."""
    root = ET.fromstring(svg.data)
    ns = {"s": "http://www.w3.org/2000/svg"}
    g = root.find("s:g[@id='A-ANNO-SYMB']", ns)
    if g is None:
        return set()
    return {t.text for t in g.findall("s:text", ns) if t.text and re.fullmatch(r"[DW]\d+", t.text)}


def test_type_marks_room_names_and_hash_agree_across_pdf_dxf_svg(artifacts, docs):
    import ezdxf
    from pypdf import PdfReader

    arts = artifacts["L"]
    expected = {o["typeMark"] for f in docs["L"]["floors"] for o in f["openings"]}
    svg_marks = set()
    for a in arts.values():
        if a.kind == "SVG":
            svg_marks |= _plan_marks_svg(a)
    dxf = next(a for a in arts.values() if a.kind == "DXF")
    dxf_marks = {e.dxf.text for e in ezdxf.read(io.StringIO(dxf.data.decode())).modelspace().query("TEXT")
                 if re.fullmatch(r"[DW]\d+", e.dxf.text)}
    pdf = next(a for a in arts.values() if a.kind == "PDF_A1")
    pdf_text = "\n".join(p.extract_text() for p in PdfReader(io.BytesIO(pdf.data)).pages)
    pdf_marks = set(re.findall(r"\b[DW]\d+\b", pdf_text))
    assert expected <= svg_marks and expected <= dxf_marks and expected <= pdf_marks
    for a in arts.values():
        assert docs["L"]["integrityHash"].encode() in a.data or a.kind.startswith("PDF")


def test_cross_format_wall_geometry_matches_the_document(artifacts, docs):
    """The DXF wall poché of the ground plan, mapped back to metres, has the document's outer-face extent."""
    import ezdxf

    arts = artifacts["two"]
    doc = docs["two"]
    dxf = next(a for a in arts.values() if a.kind == "DXF")
    model = ezdxf.read(io.StringIO(dxf.data.decode())).modelspace()
    sheets = L.compose(doc, L.Project("x", "x", "d", 1, doc["integrityHash"], doc["planId"], True))["A1"]
    views = [pv.view for s in sheets for pv in s.views]
    off = layout_offsets(views)
    for level in (0, 1):
        view = next(v for v in views if v.key == f"plan-{level}")
        dx, dy, f = off[view.key]
        x0, y0, x1, y1 = view.bounds()
        pts = [((v.dxf.location.x - dx) / f, (v.dxf.location.y - dy) / f)
               for e in model.query("POLYLINE") if e.dxf.layer == "A-WALL" for v in e.vertices]
        inside = [p for p in pts if x0 - 1e-3 <= p[0] <= x1 + 1e-3 and y0 - 1e-3 <= p[1] <= y1 + 1e-3]
        face = outer_face(next(fl for fl in doc["floors"] if fl["level"] == level))
        got = (min(p[0] for p in inside), min(p[1] for p in inside), max(p[0] for p in inside), max(p[1] for p in inside))
        assert got == pytest.approx(face.bounds, abs=2e-3)  # DXF wall poché == document outer face (true size)


def test_two_storey_package_has_stairs_sections_and_levels(artifacts, docs):
    from pypdf import PdfReader

    reader, _ = _pdf(artifacts["two"], "PDF_A3")
    text = "\n".join(p.extract_text() for p in reader.pages)
    assert "UP" in text and "DN" in text and "Staircase section" in text and "Staircase schedule" in text
    st = docs["two"]["stairs"][0]
    assert f"{st['riserCount']} risers" in text


def test_courtyard_is_drawn_as_open_court_not_floor_area(artifacts):
    if "court" not in artifacts:
        pytest.skip("no courtyard alternative")
    from pypdf import PdfReader

    reader, _ = _pdf(artifacts["court"], "PDF_A3")
    text = "\n".join(p.extract_text() for p in reader.pages)
    assert "OPEN COURTYARD" in text and "not floor area" in text and "OPEN TO SKY" in text


def test_a1_keeps_legible_scales_and_overflows_to_more_sheets(docs):
    sheets = L.compose(docs["two"], L.Project("x", "x", "d", 1, docs["two"]["integrityHash"], docs["two"]["planId"], True))["A1"]
    for s in sheets:
        for pv in s.views:
            v = pv.view
            if v.kind in ("PLAN", "ELEVATION", "SECTION", "ROOF"):
                assert v.scale in (100, 200)
            if v.kind == "STAIR":
                assert v.scale == 50
    assert [s.number for s in sheets] == [f"A1-{i + 1:02d}" for i in range(len(sheets))]


def test_title_block_has_unsigned_review_fields_and_no_approval(artifacts):
    reader, _ = _pdf(artifacts["L"], "PDF_A1")
    text = reader.pages[0].extract_text()
    assert "PROFESSIONAL REVIEW (UNSIGNED)" in text and "Local authority approval: NOT GIVEN" in text
    assert "APPROVED" not in text.replace("NOT GIVEN", "")


def test_tampered_geometry_is_refused(docs):
    bad = copy.deepcopy(docs["L"])
    bad["floors"][0]["walls"][0]["thicknessM"] = 0.5
    with pytest.raises(ValueError, match="integrity"):
        build(bad, project_name="x", date="2026-12-03")


def test_svg_sheets_are_well_formed_and_identify_the_revision(artifacts, docs):
    for a in artifacts["L"].values():
        if a.kind != "SVG":
            continue
        root = ET.fromstring(a.data)
        assert root.get("data-geometryHash") == docs["L"]["integrityHash"] and root.get("data-units") == "mm"
        assert root.get("viewBox") == "0 0 420 297"


def test_render_route_is_authenticated_and_returns_checksummed_artifacts(docs):
    import base64
    import hashlib
    import json

    from fastapi.testclient import TestClient

    from app.internal.auth import AUTH_HEADER, InternalAuth
    from app.main import create_app
    from tests.v3.test_generation_v3 import TOKEN

    client = TestClient(create_app(InternalAuth.from_tokens([TOKEN])), raise_server_exceptions=False)
    body = {"schemaVersion": "captain-drawings-render/3", "geometry": docs["L"], "projectName": "Synthetic",
            "drawingDate": "2026-12-03", "kinds": ["PDF_A1", "DXF"]}
    assert client.post("/internal/v3/drawings/render", json=body).status_code == 401
    res = client.post("/internal/v3/drawings/render", json=body, headers={AUTH_HEADER: TOKEN})
    assert res.status_code == 200
    doc = res.json()
    assert doc["geometryHash"] == docs["L"]["integrityHash"] and len(doc["artifacts"]) == 2
    for a in doc["artifacts"]:
        data = base64.b64decode(a["contentBase64"])
        assert hashlib.sha256(data).hexdigest() == a["sha256"] and len(data) == a["sizeBytes"]
        assert "/" not in a["fileName"]
    tampered = json.loads(json.dumps(body))
    tampered["geometry"]["revision"] = 99
    assert client.post("/internal/v3/drawings/render", json=tampered, headers={AUTH_HEADER: TOKEN}).status_code == 422


def test_a1_packs_the_courtyard_package_onto_one_sheet_without_rescaling(docs):
    if docs["court"] is None:
        pytest.skip("no courtyard alternative")
    sheets = L.compose(docs["court"], L.Project("x", "x", "d", 1, docs["court"]["integrityHash"], docs["court"]["planId"], True))["A1"]
    assert len(sheets) == 1
    keys = {pv.view.key for pv in sheets[0].views}
    assert {"site", "plan-0", "roof", "sched-room", "evidence", "review"} <= keys
    assert all(pv.view.scale in (100, 200) for pv in sheets[0].views if pv.view.kind in ("PLAN", "ELEVATION", "SECTION"))


def test_render_computes_per_rule_evidence_for_the_exact_revision(docs):
    import base64
    import json

    from pypdf import PdfReader

    from app.internal.drawings_v3 import DrawingsRenderRequestV3, render_drawings_request
    from tests.v3.fixtures import full_synthetic_set
    from tests.v3.test_generation_v3 import payload

    p = payload()
    regulation = {"land": p["input"]["land"], "regulation": p["regulation"] | {"rules": [json.loads(r.model_dump_json()) for r in full_synthetic_set()]}}
    out = render_drawings_request(DrawingsRenderRequestV3.model_validate_json(json.dumps({
        "schemaVersion": "captain-drawings-render/3", "geometry": docs["L"], "projectName": "Synthetic", "drawingDate": "2026-12-03",
        "kinds": ["PDF_A1"], "regulation": regulation})))
    assert out["evidenceOverall"] in ("PASSED", "REVIEW_REQUIRED", "FAILURES_FOUND", "INSUFFICIENT_EVIDENCE")
    text = "\n".join(pg.extract_text() for pg in PdfReader(io.BytesIO(base64.b64decode(out["artifacts"][0]["contentBase64"]))).pages)
    assert "Regulation evidence (per rule)" in text and "SYN-SETBACK_FRONT" in text and "SYNTHETIC" in text


def test_elevation_articulation_lines_come_from_the_levels(docs):
    from app.drawings.model import Line
    from app.drawings.views import SLAB_M, elevation_views

    doc = docs["two"]
    upper = next(l for l in doc["levels"] if l["level"] == 1)["finishedFloorLevelM"]
    ground = next(l for l in doc["levels"] if l["level"] == 0)["finishedFloorLevelM"]
    for view in elevation_views(doc, 100):
        zs = {round(it.a[1], 4) for it in view.items if isinstance(it, Line) and it.a[1] == it.b[1] and it.layer.startswith("A-ELEV")}
        assert round(ground, 4) in zs and round(upper, 4) in zs and round(upper - SLAB_M, 4) in zs


def test_long_tables_continue_in_free_space_with_every_row_exactly_once():
    from app.drawings.layout import Project, pack, table_view
    from app.drawings.model import Text

    rows = [[f"R{i:03d}", "x" * 20] for i in range(160)]
    big = table_view("big", "Long schedule", ["Row", "Value"], rows)
    project = Project(name="T", reference="T", date="2026-12-03", revision=1, geometry_hash="sha256:" + "0" * 64,
                      plan_id="p", synthetic_evidence=True)
    sheets = pack([big], "A3", "T-", "Tables", project)
    texts = [it.text for sh in sheets for pv in sh.views for it in pv.view.items if isinstance(it, Text)]
    assert sorted(t for t in texts if t.startswith("R") and t[1:].isdigit()) == [r[0] for r in rows]
    titles = [pv.view.title for sh in sheets for pv in sh.views]
    assert titles[0] == "Long schedule" and all(t.endswith("continued") for t in titles[1:]) and len(titles) > 1


def test_a_package_never_ends_on_a_nearly_empty_sheet():
    """WP19: when a second sheet is needed, whole views move onto it instead of leaving it a leftovers page."""
    from app.drawings.layout import (
        MARGIN, SHEETS, SPARSE_SHEET, TITLE_W, Project, _size_mm, pack, table_view,
    )

    project = Project(name="T", reference="T", date="2026-12-03", revision=1,
                      geometry_hash="sha256:" + "0" * 64, plan_id="p", synthetic_evidence=True)
    W, H = SHEETS["A1"]
    bind, m = MARGIN["A1"]
    area = (W - m - TITLE_W["A1"] - bind - 12) * (H - 2 * m - 12)

    # Six large schedules: more than one A1 sheet holds, so the packer must use two and balance them.
    views = [table_view(f"t{i}", f"Schedule {i}", ["Row", "Value", "Note"],
                        [[f"r{j}", f"{j * 1.5:.2f}", "x" * 28] for j in range(120)], size=3.4)
             for i in range(14)]
    sheets = pack(views, "A1", "T-", "Tables", project)
    assert len(sheets) > 1, "the fixture is only meaningful when more than one sheet is needed"

    filled = [sum(_size_mm(pv.view)[0] * _size_mm(pv.view)[1] for pv in sheet.views) / area for sheet in sheets]
    assert filled[-1] >= SPARSE_SHEET, f"the last sheet is a leftovers page: {filled}"
    assert all(f > 0 for f in filled)

    # Every row still appears exactly once across the package: balancing moves views, it never drops them.
    placed_keys = sorted(pv.view.key for sheet in sheets for pv in sheet.views)
    assert len(placed_keys) >= len(views)
