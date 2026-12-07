"""Synthetic survey plans for tests. Every name and number is made up; no real survey is reproduced.

Coordinates are PDF points measured from the TOP-left, so the layouts read like the page.
"""
from math import atan2, cos, hypot, sin

PAGE_W, PAGE_H = 595, 842


def _escape(text: str) -> str:
    return text.replace("\\", "\\\\").replace("(", "\\(").replace(")", "\\)")


class Sheet:
    def __init__(self, width: int = PAGE_W, height: int = PAGE_H, rotate: int = 0):
        self.width, self.height, self.rotate = width, height, rotate
        self.ops: list[str] = []

    def text(self, x: float, top: float, value: str, size: float = 9) -> "Sheet":
        self.ops.append(f"BT /F1 {size} Tf {x} {self.height - top} Td ({_escape(value)}) Tj ET")
        return self

    def line(self, x1, y1, x2, y2, width: float = 0.6, dashed: bool = False) -> "Sheet":
        dash = "[4 3] 0 d " if dashed else "[] 0 d "
        self.ops.append(f"{dash}{width} w {x1} {self.height - y1} m {x2} {self.height - y2} l S")
        return self

    def polyline(self, points, close: bool = False) -> "Sheet":
        pairs = list(zip(points, points[1:]))
        if close:
            pairs.append((points[-1], points[0]))
        for (a, b) in pairs:
            self.line(a[0], a[1], b[0], b[1])
        return self

    def triangle(self, a, b, c, outlined: bool = False) -> "Sheet":
        h = self.height
        # "b" closes, fills and strokes, as CAD exports commonly draw solid arrowheads.
        paint = "[] 0 d 0.1 w {} b" if outlined else "{} f"
        self.ops.append(paint.format(f"{a[0]} {h - a[1]} m {b[0]} {h - b[1]} l {c[0]} {h - c[1]} l"))
        return self

    def dimension(self, a, b, label: str, size: float = 15, outlined: bool = False) -> "Sheet":
        """A dimension line with filled arrowheads and its value lettered as STROKES (as CAD SHX text is)."""
        angle = atan2(b[1] - a[1], b[0] - a[0])
        self.line(a[0], a[1], b[0], b[1])
        for tip, sign in ((a, 1), (b, -1)):
            base = (tip[0] + sign * 12 * cos(angle), tip[1] + sign * 12 * sin(angle))
            self.triangle(tip, (base[0] - 2.2 * sin(angle), base[1] + 2.2 * cos(angle)),
                          (base[0] + 2.2 * sin(angle), base[1] - 2.2 * cos(angle)), outlined)
        length = hypot(b[0] - a[0], b[1] - a[1])
        reading = angle
        if cos(reading) < 0 or (abs(cos(reading)) < 1e-6 and sin(reading) > 0):
            reading += 3.141592653589793
        ux, uy = cos(reading), sin(reading)
        up = (uy, -ux)
        width = len(label) * size * 0.75
        mid = ((a[0] + b[0]) / 2, (a[1] + b[1]) / 2)
        assert width < length
        for index, char in enumerate(label):
            for seg in _GLYPHS[char]:
                points = []
                for gx, gy in seg:
                    along = -width / 2 + index * size * 0.75 + gx * size * 0.5
                    rise = 4 + gy * size
                    points.append((mid[0] + ux * along + up[0] * rise, mid[1] + uy * along + up[1] * rise))
                self.polyline(points)
        return self

    def build(self, *more: "Sheet") -> bytes:
        return build_pdf([self, *more])


_GLYPHS = {
    "0": [[(0.2, 0), (0.8, 0), (1, .2), (1, .8), (.8, 1), (.2, 1), (0, .8), (0, .2), (.2, 0)]],
    "1": [[(.2, .75), (.55, 1), (.55, 0)]],
    "2": [[(0, .8), (.2, 1), (.8, 1), (1, .8), (1, .6), (0, 0), (1, 0)]],
    "3": [[(0, .85), (.2, 1), (.8, 1), (1, .8), (1, .65), (.75, .5), (.35, .5)],
          [(.75, .5), (1, .35), (1, .2), (.8, 0), (.2, 0), (0, .15)]],
    "4": [[(.75, 0), (.75, 1), (0, .3), (1, .3)]],
    "5": [[(1, 1), (.05, 1), (0, .55), (.75, .55), (1, .35), (1, .2), (.8, 0), (.2, 0), (0, .15)]],
    "6": [[(.9, 1), (.35, .8), (0, .4), (0, .2), (.2, 0), (.8, 0), (1, .2), (1, .35), (.8, .55), (.05, .45)]],
    "7": [[(0, 1), (1, 1), (.35, 0)]],
    "8": [[(.25, .5), (0, .7), (0, .85), (.2, 1), (.8, 1), (1, .85), (1, .7), (.75, .5), (.25, .5), (0, .3),
           (0, .15), (.2, 0), (.8, 0), (1, .15), (1, .3), (.75, .5)]],
    "9": [[(.1, 0), (.65, .2), (1, .6), (1, .8), (.8, 1), (.2, 1), (0, .8), (0, .65), (.2, .45), (.95, .55)]],
    ".": [[(.35, 0), (.5, 0), (.5, .1), (.35, .1), (.35, 0)]],
}


def build_pdf(sheets: list[Sheet]) -> bytes:
    objects = [b"<< /Type /Catalog /Pages 2 0 R >>", b"", b"<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>"]
    kids = []
    for sheet in sheets:
        content = "\n".join(sheet.ops).encode("latin-1")
        page_id = len(objects) + 1
        kids.append(f"{page_id} 0 R")
        objects.append(
            f"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {sheet.width} {sheet.height}] /Rotate {sheet.rotate} "
            f"/Resources << /Font << /F1 3 0 R >> >> /Contents {page_id + 1} 0 R >>".encode())
        objects.append(b"<< /Length " + str(len(content)).encode() + b" >>\nstream\n" + content + b"\nendstream")
    objects[1] = f"<< /Type /Pages /Kids [{' '.join(kids)}] /Count {len(kids)} >>".encode()
    pdf = bytearray(b"%PDF-1.4\n")
    offsets = []
    for index, obj in enumerate(objects, start=1):
        offsets.append(len(pdf))
        pdf.extend(f"{index} 0 obj\n".encode() + obj + b"\nendobj\n")
    xref = len(pdf)
    pdf.extend(f"xref\n0 {len(objects) + 1}\n0000000000 65535 f \n".encode())
    for offset in offsets:
        pdf.extend(f"{offset:010d} 00000 n \n".encode())
    pdf.extend(f"trailer\n<< /Size {len(objects) + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF".encode())
    return bytes(pdf)


def table(sheet: Sheet, top: float, headers: list[tuple[float, str, str]], rows: list[list[str]]) -> Sheet:
    """headers: (x, first line, second line). Rows align under the header x positions."""
    for x, first, second in headers:
        sheet.text(x, top, first, 10)
        if second:
            sheet.text(x + 8, top + 9, second, 7)
    for index, row in enumerate(rows):
        for (x, _, _), value in zip(headers, row):
            if value:
                sheet.text(x + 14, top + 40 + index * 24, value, 9)
    return sheet


def local_survey(*, lot="7", area="455.20", total=None, lm="01", kuli="06.50",
                 words="One Lachchams (V.C) & Six decimal Five Zero Kulies only.") -> Sheet:
    """A made-up plan in the common northern-province table layout."""
    sheet = Sheet()
    sheet.text(250, 420, "Scale : 1:400", 11).text(270, 442, "PLAN", 20)
    sheet.text(150, 470, 'of One (1) Lot of Land called " Sample Thottam "', 9)
    sheet.text(180, 490, "Grama Niladhari Division No : Sample North (J/12)", 9)
    sheet.text(160, 506, "Bearing Assessment No.45, Temple Road, Ward No.03", 9)
    sheet.text(180, 522, "Within the Municipal Council Limits of Jaffna", 9)
    sheet.text(60, 545, "Village   : Sample Village East", 9).text(380, 545, "District: Jaffna", 9)
    sheet.text(60, 565, "D.S.Division : Nallur", 9).text(380, 565, "Province : Northern", 9)
    sheet.text(60, 590, "Bounded as above and Containing in Extent", 9)
    headers = [(62, "Lot No.", ""), (140, "Sq.Metres", ""), (228, "Lachchams", "(VC)"), (322, "Kulies", ""),
               (470, "Remarks", "")]
    table(sheet, 610, headers, [[lot, area, lm, kuli, ""], ["", "", "", "", ""]])
    sheet.text(380, 636, "Part of Lot 1 in Plan No.457 dated 2003.08.16", 7)
    sheet.text(72, 676, "Total", 9).text(154, 676, total or area, 9).text(242, 676, lm, 9).text(336, 676, kuli, 9)
    if words:
        sheet.text(60, 700, f"Extent in Words : {words}", 9)
    sheet.text(200, 130, f"Lot {lot}", 11)
    sheet.text(180, 70, "Lane", 10).text(420, 200, "Road (RDA)", 10)
    sheet.text(430, 70, "To Point Pedro", 8).text(430, 330, "From Jaffna", 8)
    sheet.text(420, 300, ":  Street Line (50 feet)", 8)
    return sheet
