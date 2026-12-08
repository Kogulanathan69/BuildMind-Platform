"""Vector PDF writer with embedded, subset Unicode fonts (Work Package 07).

* Pages are true sheet sizes (A1 841 × 594 mm, A3 420 × 297 mm); drawings keep their scale (mm -> pt exactly).
* Fonts: each Noto font actually used is subset (fontTools, glyph ids retained) and embedded as a CIDFontType2
  (FontFile2) under a Type0 font with Identity-H encoding, a /W width array and a /ToUnicode CMap. Glyphs come from
  HarfBuzz shaping (app.drawings.text), positioned with TJ adjustments, so ligatures, kerning, Tamil and Sinhala
  conjuncts and marks render without any viewer font substitution.
* Every text run is also wrapped in a /Span with /ActualText (logical order), so extraction of complex scripts
  returns the original string.
* The document Info dictionary carries the plan id, revision and authoritative geometry hash.
"""
from __future__ import annotations

import io
import zlib
from math import cos, radians, sin

from app.drawings.model import DASHES, FILLS, Sheet
from app.drawings.render import arc_points, paper_items, weight
from app.drawings.text import FONT_LICENSE, shape, ttfont

PT = 72.0 / 25.4


def _n(v: float) -> str:
    s = f"{v:.3f}".rstrip("0").rstrip(".")
    return s if s not in ("-0", "") else "0"


def _pdf_str(s: str) -> str:
    return "(" + s.replace("\\", "\\\\").replace("(", "\\(").replace(")", "\\)") + ")"


def _utf16(s: str) -> str:
    return "<FEFF" + s.encode("utf-16-be").hex().upper() + ">"


class _Fonts:
    def __init__(self):
        self.used: dict[str, dict[int, str]] = {}  # font key -> gid -> unicode text

    def name(self, key: str) -> str:
        return "F" + str(list(self.used).index(key) + 1)

    def note(self, key: str, gid: int, text: str) -> None:
        glyphs = self.used.setdefault(key, {})
        if text or gid not in glyphs:
            glyphs[gid] = glyphs.get(gid) or text


def _text_ops(fonts: _Fonts, x_pt: float, y_pt: float, text: str, size_pt: float, anchor: str, valign: str,
              rotation: float, bold: bool) -> str:
    glyphs = shape(text, bold)
    if not glyphs:
        return ""
    total = sum(g.advance for g in glyphs) * size_pt
    dx = -total if anchor == "end" else -total / 2 if anchor == "middle" else 0.0
    dy = {"base": 0.0, "middle": -0.35 * size_pt, "top": -0.75 * size_pt}[valign]
    a = radians(rotation)
    ca, sa = cos(a), sin(a)
    ox, oy = x_pt + dx * ca - dy * sa, y_pt + dx * sa + dy * ca
    ops = [f"/Span <</ActualText {_utf16(text)}>> BDC BT"]
    # group consecutive glyphs of one font into TJ runs
    i = 0
    while i < len(glyphs):
        key = glyphs[i].font
        run = []
        while i < len(glyphs) and glyphs[i].font == key and abs(glyphs[i].y) < 1e-9:
            run.append(glyphs[i])
            i += 1
        if not run:  # glyph with a vertical offset: position it alone
            run = [glyphs[i]]
            i += 1
        g0 = run[0]
        font = ttfont(key)
        upem = font["head"].unitsPerEm
        hmtx = font["hmtx"]
        gx, gy = g0.x * size_pt, g0.y * size_pt
        px, py = ox + gx * ca - gy * sa, oy + gx * sa + gy * ca
        parts = []
        pen = g0.x
        for g in run:
            fonts.note(key, g.gid, g.text)
            adj = (pen - g.x) * 1000.0
            if abs(adj) > 0.01:
                parts.append(_n(adj))
            parts.append(f"<{g.gid:04X}>")
            name = font.getGlyphOrder()[g.gid]
            pen = g.x + hmtx[name][0] / upem
        ops.append(f"/{fonts.name(key)} {_n(size_pt)} Tf {_n(ca)} {_n(sa)} {_n(-sa)} {_n(ca)} {_n(px)} {_n(py)} Tm [{' '.join(parts)}] TJ")
    ops.append("ET EMC")
    return "\n".join(ops)


def _content(sheet: Sheet, fonts: _Fonts) -> bytes:
    ops = ["1 J 1 j"]
    for kind, data, it in paper_items(sheet):
        w = weight(it) * PT
        dash = getattr(it, "dash", None)
        dash_op = f"[{' '.join(_n(d * PT) for d in DASHES[dash])}] 0 d" if dash else "[] 0 d"
        if kind == "line":
            (x1, y1), (x2, y2) = data
            ops.append(f"{dash_op} {_n(w)} w {_n(x1 * PT)} {_n(y1 * PT)} m {_n(x2 * PT)} {_n(y2 * PT)} l S")
        elif kind == "poly":
            pts = data
            path = f"{_n(pts[0][0] * PT)} {_n(pts[0][1] * PT)} m " + " ".join(f"{_n(x * PT)} {_n(y * PT)} l" for x, y in pts[1:])
            if it.closed:
                path += " h"
            g = FILLS.get(it.fill) if it.fill else None
            stroke = it.stroke and weight(it) > 0
            if g is not None:
                op = "B" if stroke else "f"
                ops.append(f"{dash_op} {_n(w)} w {_n(g)} g {path} {op} 0 g")
            elif stroke:
                ops.append(f"{dash_op} {_n(w)} w {path} S")
        elif kind == "arc":
            c, r, a0, a1 = data
            pts = arc_points(c, r, a0, a1)
            ops.append(f"[] 0 d {_n(w)} w {_n(pts[0][0] * PT)} {_n(pts[0][1] * PT)} m " +
                       " ".join(f"{_n(x * PT)} {_n(y * PT)} l" for x, y in pts[1:]) + " S")
        elif kind == "circle":
            (cx, cy), r = data
            pts = arc_points((cx, cy), r, 0, 360)
            path = f"{_n(pts[0][0] * PT)} {_n(pts[0][1] * PT)} m " + " ".join(f"{_n(x * PT)} {_n(y * PT)} l" for x, y in pts[1:]) + " h"
            ops.append(f"[] 0 d {_n(w)} w " + (f"1 g {path} B 0 g" if it.fill == "white" else f"{path} S"))
        elif kind == "text":
            x, y = data
            ops.append(_text_ops(fonts, x * PT, y * PT, it.text, it.size_mm * PT, it.anchor, it.valign, it.rotation, it.bold))
    return "\n".join(o for o in ops if o).encode("ascii")


def _subset(key: str, gids: list[int]) -> bytes:
    from fontTools import subset

    font = ttfont(key)
    from copy import deepcopy

    f = deepcopy(font)
    opts = subset.Options()
    opts.retain_gids = True
    opts.notdef_outline = True
    opts.layout_features = []
    opts.name_IDs = ["*"]
    opts.drop_tables += ["GSUB", "GPOS", "GDEF", "STAT", "HVAR", "MVAR", "avar", "fvar", "gvar"]
    sub = subset.Subsetter(opts)
    sub.populate(gids=sorted(set(gids) | {0}))
    sub.subset(f)
    buf = io.BytesIO()
    f.save(buf)
    return buf.getvalue()


def _tounicode(glyphs: dict[int, str]) -> bytes:
    lines = ["/CIDInit /ProcSet findresource begin", "12 dict begin", "begincmap",
             "/CIDSystemInfo << /Registry (Adobe) /Ordering (UCS) /Supplement 0 >> def",
             "/CMapName /Adobe-Identity-UCS def", "/CMapType 2 def", "1 begincodespacerange", "<0000> <FFFF>", "endcodespacerange"]
    items = [(g, t) for g, t in sorted(glyphs.items()) if t]
    for i in range(0, len(items), 100):
        chunk = items[i:i + 100]
        lines.append(f"{len(chunk)} beginbfchar")
        for g, t in chunk:
            lines.append(f"<{g:04X}> <{t.encode('utf-16-be').hex().upper()}>")
        lines.append("endbfchar")
    lines += ["endcmap", "CMapName currentdict /CMap defineresource pop", "end", "end"]
    return "\n".join(lines).encode("ascii")


def sheets_pdf(sheets: list[Sheet], meta: dict, title: str) -> bytes:
    fonts = _Fonts()
    contents = [_content(s, fonts) for s in sheets]
    objects: list[bytes] = []

    def add(body: bytes | str) -> int:
        objects.append(body.encode("latin-1") if isinstance(body, str) else body)
        return len(objects)

    def stream(data: bytes, extra: str = "") -> int:
        comp = zlib.compress(data, 9)
        return add(f"<< /Length {len(comp)} /Filter /FlateDecode {extra}>>\nstream\n".encode("latin-1") + comp + b"\nendstream")

    font_refs = {}
    for key, glyphs in fonts.used.items():
        font = ttfont(key)
        data = _subset(key, list(glyphs))
        ff = stream(data, f"/Length1 {len(data)} ")
        upem = font["head"].unitsPerEm
        hhea, os2 = font["hhea"], font["OS/2"]
        x_min, y_min, x_max, y_max = (font["head"].xMin, font["head"].yMin, font["head"].xMax, font["head"].yMax)
        k = 1000.0 / upem
        base = font["name"].getDebugName(6) or key
        tag = "BMFT" + chr(65 + list(fonts.used).index(key)) * 2
        fd = add(f"<< /Type /FontDescriptor /FontName /{tag}+{base} /Flags 4 /FontBBox [{_n(x_min * k)} {_n(y_min * k)} "
                 f"{_n(x_max * k)} {_n(y_max * k)}] /ItalicAngle 0 /Ascent {_n(hhea.ascent * k)} /Descent {_n(hhea.descent * k)} "
                 f"/CapHeight {_n(getattr(os2, 'sCapHeight', hhea.ascent) * k)} /StemV 80 /FontFile2 {ff} 0 R >>")
        order = font.getGlyphOrder()
        hmtx = font["hmtx"]
        widths = " ".join(f"{g} [{_n(hmtx[order[g]][0] * k)}]" for g in sorted(glyphs))
        cid = add(f"<< /Type /Font /Subtype /CIDFontType2 /BaseFont /{tag}+{base} /CIDSystemInfo << /Registry (Adobe) "
                  f"/Ordering (Identity) /Supplement 0 >> /FontDescriptor {fd} 0 R /W [{widths}] /CIDToGIDMap /Identity >>")
        tu = stream(_tounicode(glyphs))
        font_refs[fonts.name(key)] = add(f"<< /Type /Font /Subtype /Type0 /BaseFont /{tag}+{base} /Encoding /Identity-H "
                                         f"/DescendantFonts [{cid} 0 R] /ToUnicode {tu} 0 R >>")
    font_dict = " ".join(f"/{n} {r} 0 R" for n, r in font_refs.items())
    pages_id = len(objects) + 2 * len(sheets) + 1
    page_ids = []
    for s, data in zip(sheets, contents):
        c = stream(data)
        page_ids.append(add(f"<< /Type /Page /Parent {pages_id} 0 R /MediaBox [0 0 {_n(s.width_mm * PT)} {_n(s.height_mm * PT)}] "
                            f"/Resources << /Font << {font_dict} >> >> /Contents {c} 0 R "
                            f"/UserUnit 1 >>"))
    assert len(objects) + 1 == pages_id
    add(f"<< /Type /Pages /Kids [{' '.join(f'{p} 0 R' for p in page_ids)}] /Count {len(page_ids)} >>")
    info = add("<< " + " ".join(f"/{k} {_utf16(str(v))}" for k, v in [
        ("Title", title), ("Producer", "BuildMind drawing engine (bm-drawings/3)"), ("Creator", "BuildMind"),
        ("Subject", f"Plan {meta.get('planId')} revision {meta.get('revision')} geometry {meta.get('geometryHash')}"),
        ("Keywords", f"geometryHash={meta.get('geometryHash')}; status=PRELIMINARY CONCEPT; fonts={FONT_LICENSE}"),
        *[(f"BM{k[0].upper()}{k[1:]}", v) for k, v in sorted(meta.items())],
    ]) + " >>")
    catalog = add(f"<< /Type /Catalog /Pages {pages_id} 0 R /MarkInfo << /Marked true >> >>")
    out = io.BytesIO()
    out.write(b"%PDF-1.7\n%\xe2\xe3\xcf\xd3\n")
    offsets = []
    for i, body in enumerate(objects, 1):
        offsets.append(out.tell())
        out.write(f"{i} 0 obj\n".encode() + body + b"\nendobj\n")
    xref = out.tell()
    out.write(f"xref\n0 {len(objects) + 1}\n0000000000 65535 f \n".encode())
    for off in offsets:
        out.write(f"{off:010d} 00000 n \n".encode())
    out.write(f"trailer\n<< /Size {len(objects) + 1} /Root {catalog} 0 R /Info {info} 0 R >>\nstartxref\n{xref}\n%%EOF\n".encode())
    return out.getvalue()
