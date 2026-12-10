"""Lot/extent tables on survey plans, read by column position.

A header line is recognised from what its cells say (any order, any of several spellings); a value belongs to the
column it stands under. Heading words are never accepted as values.
"""
import re
from dataclasses import dataclass, field

from app.survey.layout import Line, PageLayout, Word
from app.survey.units import culture, parse_area_unit

NUMBER = r"\d{1,3}(?:,\d{3})+(?:\.\d+)?|\d+(?:[.,]\d+)?"
LOT_TOKEN = re.compile(r"^(?:\d{1,4}[A-Z]?|[A-Z]\d{0,3})(?:[/-]\d{1,3})?$")
ARP_VALUE = re.compile(r"^(\d+)A?\s*[-–:]\s*(\d+)R?\s*[-–:]\s*(\d+(?:\.\d+)?)P?$", re.IGNORECASE)
_LOT_HEADING = re.compile(r"^lot(?:\s*(?:no\.?|number|#))?\.?$|^(?:கட்டு|துண்டு)\s*இல\.?$|^කැබලි\s*අංකය?$", re.IGNORECASE)
_ARP_HEADING = re.compile(r"\bA\s*[-.,]?\s*R\s*[-.,]?\s*P\b\.?", re.IGNORECASE)
_EXTENT_HEADING = re.compile(r"^(?:extent|area|பரப்பளவு|විශාලත්වය)$", re.IGNORECASE)
_REMARKS_HEADING = re.compile(r"^(?:remarks?|குறிப்பு(?:கள்)?|සටහන්)$", re.IGNORECASE)


def number_of(text: str) -> float | None:
    """'1,200' is twelve hundred; '701,58' (an OCR or European decimal comma) is 701.58."""
    token = (text or "").strip()
    if not re.fullmatch(NUMBER, token):
        return None
    if re.fullmatch(r"\d{1,3}(?:,\d{3})+(?:\.\d+)?", token):
        return float(token.replace(",", ""))
    return float(token.replace(",", "."))


@dataclass
class Column:
    kind: str  # lot, m2, ft2, perch, rood, acre, hectare, lachcham, kuli, arp, extent, remarks
    words: list[Word]
    heading: str
    qualifier: str | None = None

    @property
    def centre(self) -> float:
        return (min(w.x0 for w in self.words) + max(w.x1 for w in self.words)) / 2


@dataclass
class Cell:
    column: Column
    text: str
    words: list[Word]


@dataclass
class Row:
    line: Line
    cells: dict[str, Cell] = field(default_factory=dict)
    is_total: bool = False


@dataclass
class Table:
    page: PageLayout
    columns: list[Column]
    rows: list[Row]


def _kind(text: str) -> str | None:
    cleaned = text.strip(" :|")
    if _LOT_HEADING.match(cleaned):
        return "lot"
    if _ARP_HEADING.fullmatch(cleaned):
        return "arp"
    if _EXTENT_HEADING.match(cleaned):
        return "extent"
    if _REMARKS_HEADING.match(cleaned):
        return "remarks"
    return parse_area_unit(cleaned)


def _header(line: Line) -> list[Column]:
    words = [w for w in line.words if w.text.strip(" |:")]
    columns, unmatched, index = [], 0, 0
    while index < len(words):
        for size in (3, 2, 1):
            group = words[index:index + size]
            if len(group) < size:
                continue
            if size > 1 and any(b.x0 - a.x1 > 1.4 * a.height for a, b in zip(group, group[1:])):
                continue
            text = " ".join(w.text for w in group)
            kind = _kind(text)
            if kind:
                columns.append(Column(kind, list(group), text, culture(text)))
                index += size
                break
        else:
            unmatched += 1
            index += 1
    kinds = {c.kind for c in columns}
    measured = kinds - {"lot", "remarks", "extent"}
    if len(columns) < 2 or not (measured or {"lot", "extent"} <= kinds):
        return []
    has_value = any(re.search(r"\d{2,}|\d[.,]\d", w.text) for w in words if _kind(w.text) is None)
    if has_value or unmatched > max(1, len(words) * 0.35):
        return []
    return columns


def _column_at(columns: list[Column], word: Word) -> Column:
    # A remarks column is free wording, usually much wider than its heading: it starts where the figures end.
    last = max(columns, key=lambda c: c.centre)
    if last.kind == "remarks" and len(columns) > 1:
        figures = max((c for c in columns if c is not last), key=lambda c: c.centre)
        # Wording that begins beyond the last heading is a remark even when it starts close to the last figure;
        # a figure or lot code there may only be set wide of its heading, so it needs a clear gap.
        edge = max(w.x1 for w in figures.words)
        text = word.text.strip("|")
        wording = number_of(text) is None and not LOT_TOKEN.match(text)
        if word.x0 > edge + (0 if wording else 2 * word.height):
            return last
    return min(columns, key=lambda c: abs(c.centre - word.cx))


def _absorb_subheading(columns: list[Column], line: Line) -> None:
    for column in columns:
        mine = [w for w in line.words if _column_at(columns, w) is column]
        if not mine:
            continue
        text = " ".join(w.text for w in mine)
        if _ARP_HEADING.search(text):
            column.kind = "arp"
        elif column.kind == "extent" and parse_area_unit(text.strip(" ()")):
            column.kind = parse_area_unit(text.strip(" ()"))
        column.qualifier = column.qualifier or culture(text)
        column.heading = f"{column.heading} {text}"


def _row(columns: list[Column], line: Line) -> Row | None:
    row = Row(line, is_total=any(re.fullmatch(r"total:?|மொத்தம்|එකතුව", w.text, re.IGNORECASE) for w in line.words))
    grouped: dict[int, list[Word]] = {}
    for word in line.words:
        text = word.text.strip("|")
        if not text or re.fullmatch(r"total:?|மொத்தம்|එකතුව", text, re.IGNORECASE):
            continue
        column = _column_at(columns, word)
        if column.kind != "remarks":
            grouped.setdefault(columns.index(column), []).append(word)
    values = 0
    for index, words in grouped.items():
        column = columns[index]
        text = " ".join(w.text.strip("|") for w in words)
        if column.kind == "lot":
            token = re.sub(r"^lot\s*", "", text, flags=re.IGNORECASE)
            if LOT_TOKEN.match(token):
                row.cells["lot"] = Cell(column, token, words)
                continue
        elif column.kind == "arp":
            if ARP_VALUE.match(text.replace(" ", "")):
                row.cells["arp"] = Cell(column, text.replace(" ", ""), words)
                values += 1
                continue
        elif number_of(text) is not None:
            row.cells[column.kind] = Cell(column, text, words)
            values += 1
            continue
        if re.fullmatch(r"[-–—.\"']+", text):
            continue
        return None  # ordinary wording under the columns: not a data row
    if not row.cells or (values == 0 and (row.is_total or len(row.cells) < 1)):
        return None
    return row


def find_tables(page: PageLayout) -> list[Table]:
    if not page.positioned:
        return []
    tables = []
    lines = list(page.lines)
    for index, line in enumerate(lines):
        columns = _header(line)
        if not columns:
            continue
        height = line.height
        rows: list[Row] = []
        last = line.cy
        subheading_open = True
        for follower in lines[index + 1:]:
            if follower.cy - last > 12 * height or len(rows) >= 40 or _header(follower):
                break
            near = follower.cy - line.cy <= 2.2 * height
            if subheading_open and near and not any(re.search(r"\d", w.text) for w in follower.words):
                _absorb_subheading(columns, follower)
                continue
            row = _row(columns, follower)
            if row is None:
                continue
            subheading_open = False
            rows.append(row)
            last = follower.cy
            if row.is_total:
                break
        tables.append(Table(page, columns, rows))
    return tables
