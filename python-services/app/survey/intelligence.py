"""Turns page words into survey fields, each with its evidence.

Nothing is inferred: a value exists only where the document states it (or where a fixed unit definition converts a
stated value, which is labelled CALCULATED). Disagreements are reported, never resolved silently. Document text is
data only; it is matched against patterns and never interpreted as instructions.
"""
import re
from dataclasses import dataclass, field, replace
from uuid import UUID

from app.survey import places
from app.survey.contracts import (
    ExtractedArea,
    ExtractedMeasurement,
    ExtractedTextValue,
    PageInfo,
    SourceReference,
    SurveyExtraction,
    SurveyField,
)
from app.survey.layout import Line, PageLayout
from app.survey.measurement_extractor import extract_boundary_lengths
from app.survey.page_text import PageText
from app.survey.tables import ARP_VALUE, LOT_TOKEN, NUMBER, find_tables, number_of
from app.survey.units import ACRE_M2, CONVERSION_M2, PERCH_M2, ROOD_M2, UNIT_PATTERN, culture, parse_area_unit, parse_number_words

MAX_FIELDS = 200
NO_TEXT = "No readable text was found. Scanned documents require OCR or manual review."
NOTHING_SUPPORTED = ("No supported labelled survey measurements or metadata were found. OCR may be required for "
                     "scanned documents; otherwise manual review is needed.")
AREA_KEYS = {"m2": "area_m2", "ft2": "area_ft2", "perch": "area_perches", "rood": "area_roods", "acre": "area_acres",
             "hectare": "area_hectares", "lachcham": "area_lachchams", "kuli": "area_kulies"}
EXPECTED = ("lot_number", "area_m2", "survey_plan_number", "survey_date", "district", "village", "boundary_lengths",
            "bearings", "coordinates", "north")
# Keys a document may legitimately state several times.
REPEATABLE = {"road", "access_lane", "road_note", "earlier_plan_reference"}
LETTERING = ("road", "access_lane", "road_note")
ROAD_WARNING = "Written on the drawing. Ownership, legal width and rights of way are not determined."
M2_PER = {"area_perches": ("perch", PERCH_M2), "area_acres": ("acre", ACRE_M2), "area_roods": ("rood", ROOD_M2),
          "area_hectares": ("hectare", CONVERSION_M2["hectare"]), "area_ft2": ("square foot", CONVERSION_M2["ft2"])}


@dataclass
class Found:
    key: str
    value: str
    original: str
    page: int
    method: str
    region: list[float] | None = None
    number: float | None = None
    unit: str | None = None
    canonical: str | None = None
    classification: str = "RELIABLE"
    evidence: list[str] = field(default_factory=list)
    warnings: list[str] = field(default_factory=list)
    origin: str = "label"  # table, total, label, drawing, words
    lot: str | None = None  # the table row an area belongs to

    def conflict(self, warning: str) -> None:
        self.classification = "CONFLICTING"
        if warning not in self.warnings:
            self.warnings.append(warning)


def _flat(text: str) -> str:
    return re.sub(r"\s+", " ", text.replace("\t", " ")).strip()


def _region(page: PageLayout, line: Line, start: int, end: int) -> list[float] | None:
    """The page region of the words covering a character span of ``line.text``."""
    offset, chosen = 0, []
    for word in line.words:
        if offset < end and offset + len(word.text) > start:
            chosen.append(word)
        offset += len(word.text) + 1
    return page.region(chosen or line.words)


def _found(page: PageLayout, line: Line, key: str, value: str, match: re.Match | None = None, **extra) -> Found:
    span = (match.start(), match.end()) if match else (0, len(line.text))
    method = "OCR" if page.method == "OCR" else "PDF_TEXT"
    item = Found(key, value[:300], _flat(line.text)[:500], page.page_number, method, _region(page, line, *span), **extra)
    if method == "OCR" and item.classification == "RELIABLE":
        item.classification = "NEEDS_REVIEW"
        item.warnings.append("Read by OCR; check it against the document.")
    return item


# ---------------------------------------------------------------- tables and extent in words

def _from_tables(page: PageLayout) -> list[Found]:
    out: list[Found] = []
    for table in find_tables(page):
        data = [r for r in table.rows if not r.is_total]
        total = next((r for r in table.rows if r.is_total), None)
        several = len([r for r in data if "lot" in r.cells]) > 1
        for row in data:
            lot = row.cells["lot"].text if "lot" in row.cells else None
            for kind, cell in row.cells.items():
                heading = _flat(cell.column.heading)
                original = f"{heading}: {_flat(row.line.text)}"[:500]
                method = "OCR" if page.method == "OCR" else "PDF_TEXT"
                if kind == "lot":
                    item = Found("lot_number", cell.text, original, page.page_number, method, page.region(cell.words),
                                 origin="table", lot=lot)
                else:
                    key = "area_arp" if kind == "arp" else AREA_KEYS.get(kind)
                    if key is None:  # a column headed only "Extent": the unit is not stated
                        key = "area_unrecognised"
                    value, number = cell.text, number_of(cell.text)
                    if kind == "arp":
                        parts = ARP_VALUE.match(cell.text)
                        value = "-".join(parts.groups())
                        number = None
                    unit = {"arp": "A-R-P", "extent": None}.get(kind, kind)
                    if kind == "lachcham" and cell.column.qualifier:
                        unit = f"lachcham ({cell.column.qualifier})"
                    item = Found(key, value, original, page.page_number, method, page.region(cell.words), number=number,
                                 unit=unit, origin="table", lot=lot, evidence=[f"Table column '{heading}'."])
                    if several and lot:
                        item.warnings.append(f"Stated for lot {lot}.")
                    if key == "area_unrecognised":
                        item.warnings.append("The column does not state a unit.")
                if method == "OCR":
                    item.classification = "NEEDS_REVIEW"
                    item.warnings.append("Read by OCR; check it against the document.")
                out.append(item)
        if total and len(data) == 1:
            for kind, cell in total.cells.items():
                for item in out:
                    if item.origin == "table" and item.key == AREA_KEYS.get(kind) and item.page == page.page_number:
                        if item.number is not None and abs(item.number - (number_of(cell.text) or 0)) > 0.005:
                            item.conflict(f"The table total reads {cell.text}, but the row reads {item.value}.")
                        else:
                            item.evidence.append("Matches the table total.")
    return out


_WORDS_LINE = re.compile(r"\bextent\s+in\s+words?\b\s*[:\-=]?\s*(.+)", re.IGNORECASE)
_WORDS_PART = re.compile(
    r"((?:[A-Za-z]+[\s-]+)+?)(lachchams?|kul(?:i|y)(?:es|s)?|perch(?:es)?|acres?|roods?|hectares?|square\s+met(?:re|er)s?)\b"
    r"(?:\s*\(\s*[PV]\.?\s*C\.?\s*\))?", re.IGNORECASE)


def _extent_in_words(pages: tuple[PageLayout, ...], found: list[Found]) -> None:
    for page in pages:
        for index, line in enumerate(page.lines):
            match = _WORDS_LINE.search(line.text)
            if not match:
                continue
            text = _flat(match.group(1))
            if "only" not in text.lower() and index + 1 < len(page.lines):
                text = f"{text} {_flat(page.lines[index + 1].text)}"
            item = _found(page, line, "area_in_words", text[:300], match, origin="words")
            found.append(item)
            for part in _WORDS_PART.finditer(text):
                number = parse_number_words(re.sub(r"^\s*and\s+", "", part.group(1), flags=re.IGNORECASE))
                unit = parse_area_unit(part.group(2))
                if number is None or unit is None:
                    continue
                stated = [f for f in found if f.key == AREA_KEYS[unit] and f.origin != "words" and f.number is not None]
                if len(stated) != 1:
                    continue
                if abs(stated[0].number - number) > 0.005:
                    warning = f"The extent in words gives {number:g}, but the figure reads {stated[0].value}."
                    stated[0].conflict(warning)
                    item.conflict(warning)
                else:
                    stated[0].evidence.append("Matches the extent in words.")


# ---------------------------------------------------------------- labelled values

_FLAGS = re.IGNORECASE
_SEP = r"\s*(?:no\.?|number)?\s*[:=]\s*|\s*[:=\-]\s+"
_LABELS: tuple[tuple[str, str], ...] = (
    ("district", r"(?<![\w.])(?:district|distict|distrct|dist\.?)(?!\w)|மாவட்டம்|දිස්ත්‍රික්කය"),
    ("province", r"(?<!\w)province(?!\w)|மாகாணம்|පළාත"),
    ("ds_division", r"(?<!\w)D\.?\s*S\.?\s*Div(?:ision|\.)?(?:'?s)?|(?<!\w)divisional\s+secretar(?:y|iat)(?:'?s)?(?:\s+division)?"
                    r"|பிரதேச\s+செயலாளர்\s+பிரிவு|ප්‍රාදේශීය\s+ලේකම්\s+කොට්ඨාසය"),
    ("gn_division", r"(?<!\w)(?:grama\s+(?:niladhari|sevaka|niladari)(?:'?s)?(?:\s+div(?:ision|\.)?)?|G\.?\s*N\.?\s*Div(?:ision|\.)?)"
                    r"|கிராம\s+(?:அலுவலர்|சேவகர்)\s+பிரிவு|ග්‍රාම\s+නිලධාරි\s+වසම"),
    ("village", r"(?<!\w)village(?!\w)|(?<!\S)கிராமம்|(?<!\S)ගම(?!\S)"),
    ("town", r"(?<!\w)(?:town|city)(?!\w)|(?<!\S)நகரம்|(?<!\S)නගරය"),
    ("country", r"(?<!\w)country(?!\w)|(?<!\S)நாடு|(?<!\S)රට"),
    ("postal_address", r"(?<!\w)(?:postal\s+)?address(?!\w)|(?<!\S)முகவரி|(?<!\S)ලිපිනය"),
)
_LABELLED = [(key, re.compile(f"(?:{label})(?:{_SEP})", _FLAGS)) for key, label in _LABELS]
_ANY_LABEL = re.compile("|".join(f"(?:{label})(?:{_SEP})" for _, label in _LABELS), _FLAGS)

_ASSESSMENT = re.compile(r"\bassess?ment\s*(?:no\.?|number|#)?\s*[:.\-]?\s*(\d+[A-Za-z]?(?:\s*/\s*\d+)*)", _FLAGS)
_STREET_AFTER = re.compile(r"^\s*,\s*([^,\t]{2,60}?\b(?:road|street|lane|mawatha|veethy|veediya|place|avenue))\b", _FLAGS)
_WARD = re.compile(r"\bward\s*(?:no\.?|number)\s*[:.\-]?\s*(\d+)", _FLAGS)
_COUNCIL = r"(municipal\s+council|urban\s+council|pradeshiya\s+sabha)"
_AUTHORITY_AFTER = re.compile(rf"within\s+the\s+{_COUNCIL}\s+limits?\s+of\s+([A-Za-z][A-Za-z .'-]{{1,60}})", _FLAGS)
_AUTHORITY_BEFORE = re.compile(rf"within\s+the\s+limits?\s+of\s+(?:the\s+)?([A-Za-z][A-Za-z .'-]{{1,60}}?)\s+{_COUNCIL}", _FLAGS)
_LAND_NAME = re.compile(r"\bcalled\s*[\"“”']\s*([^\"“”'\t]{2,80}?)\s*[\"“”']", _FLAGS)
_SCALE = re.compile(r"\bscale\b\s*[:\-=]?\s*1\s*[:/]\s*(\d{2,6})\b", _FLAGS)
_PLAN_NO = r"plan\s*(?:no\.?|number)\s*[:.\-]?\s*([A-Za-z0-9/\-]*\d[A-Za-z0-9/\-]*)"
_EARLIER_PLAN = re.compile(rf"\b(?:in|of|from|on)\s+(?:survey\s+)?{_PLAN_NO}(?:\s+dated\s+([\d./\-]+))?|"
                           rf"\b(?:survey\s+)?{_PLAN_NO}\s+dated\s+([\d./\-]+)", _FLAGS)
_OWN_PLAN = re.compile(rf"^\s*(?:survey\s+)?{_PLAN_NO}", _FLAGS)
_DATE = r"(\d{4}[./\-]\d{1,2}[./\-]\d{1,2}|\d{1,2}[./\-]\d{1,2}[./\-]\d{4}|\d{1,2}(?:st|nd|rd|th)?\s+[A-Za-z]{3,9},?\s+\d{4})"
_SURVEY_DATE = re.compile(rf"\b(?:date\s+of\s+survey|survey\s+date|date\s+surveyed|surveyed\s+on)\s*[:\-=]?\s*{_DATE}", _FLAGS)
_COORDINATES = re.compile(r"\blat(?:itude)?\.?\s*[:=]?\s*(-?\d{1,2}\.\d{3,})\s*°?\s*N?\W{0,12}?\blon(?:g(?:itude)?)?\.?\s*[:=]?\s*"
                          r"(-?\d{2,3}\.\d{3,})", _FLAGS)
_LOT_LABEL = re.compile(r"(?<!\w)(?:(?:lot|block)\s*(?:number|no\.?|#)\s*[:=\-]?|(?:lot|block)\s*[:=]|"
                        r"(?:துண்டு|கட்டு)\s*இல\.?\s*[:=]?|කැබලි\s*අංකය?\s*[:=]?)\s*([A-Za-z0-9][A-Za-z0-9/\-]{0,19})", _FLAGS)
_AREA_LABEL = r"(?:(?<!\w)(?:reported\s+)?(?:land\s+)?(?:area|extent)(?!\w)(?!\s+in\s+words)|(?<!\S)(?:பரப்பளவு|විශාලත්වය))"
_UNIT = rf"(?:{UNIT_PATTERN})(?![A-Za-z²])"
_AREA = re.compile(rf"{_AREA_LABEL}\s*(?:is\s+)?[:=\-]?\s*({NUMBER})\s*({_UNIT})(\s*\(\s*[PV]\.?\s*C\.?\s*\))?", _FLAGS)
_MORE_AREA = re.compile(rf"\s*(?:[,&+]|and)?\s*({NUMBER})\s*({_UNIT})(\s*\(\s*[PV]\.?\s*C\.?\s*\))?", _FLAGS)
_AREA_ARP = re.compile(rf"{_AREA_LABEL}\s*[:=\-]?\s*(\d+)\s*A\.?\s*[-–,]?\s*(\d+)\s*R\.?\s*[-–,]?\s*(\d+(?:\.\d+)?)\s*P\b", _FLAGS)
_AREA_OTHER = re.compile(rf"{_AREA_LABEL}\s*[:=]\s*(\d+(?:\.\d+)?\s+[A-Za-z][A-Za-z ]{{2,40}})", _FLAGS)


def _clean_value(text: str) -> str:
    return _flat(text).strip(" .,;:|-")


def _labelled_places(page: PageLayout, line: Line) -> list[Found]:
    out = []
    for key, pattern in _LABELLED:
        for match in pattern.finditer(line.text):
            rest = line.text[match.end():].lstrip("\t :=")
            following = _ANY_LABEL.search(rest)
            value = _clean_value((rest[:following.start()] if following else rest).split("\t")[0])
            if not value or len(value) > 120 or not any(ch.isalpha() for ch in value):
                continue
            item = _found(page, line, key, value, match)
            if key in ("district", "province"):
                item.canonical = (places.district_key if key == "district" else places.province_key)(value)
                if item.canonical is None:
                    item.classification = "NEEDS_REVIEW"
                    item.warnings.append(f"Not a recognised {key} name; check the spelling against the document.")
            out.append(item)
    return out


def _stated_area(page: PageLayout, line: Line) -> list[Found]:
    out = []
    arp = _AREA_ARP.search(line.text)
    if arp:
        out.append(_found(page, line, "area_arp", "-".join(arp.groups()), arp, unit="A-R-P"))
        return out
    match = _AREA.search(line.text)
    qualified = culture(line.text)
    while match:
        number = number_of(match.group(1))
        unit = parse_area_unit(match.group(2))
        if number and number > 0 and unit:
            shown = f"lachcham ({qualified})" if unit == "lachcham" and qualified else unit
            out.append(_found(page, line, AREA_KEYS[unit], match.group(1), match, number=number, unit=shown))
        match = _MORE_AREA.match(line.text, match.end())
    if not out:
        other = _AREA_OTHER.search(line.text)
        if other and not _AREA.search(line.text):
            out.append(_found(page, line, "area_unrecognised", _clean_value(other.group(1)), other,
                              classification="NEEDS_REVIEW",
                              warnings=["This unit is not recognised. It is kept as written and not converted."]))
    return out


def _labelled(page: PageLayout) -> list[Found]:
    out: list[Found] = []
    previous = ""
    for line in page.lines:
        text = line.text
        out += _labelled_places(page, line)
        if not _WORDS_LINE.search(text):
            out += _stated_area(page, line)

        assessment = _ASSESSMENT.search(text)
        if assessment:
            out.append(_found(page, line, "assessment_number", assessment.group(1).replace(" ", ""), assessment))
            street = _STREET_AFTER.search(text[assessment.end():])
            if street:
                out.append(_found(page, line, "street", _clean_value(street.group(1))))
        ward = _WARD.search(text)
        if ward:
            out.append(_found(page, line, "ward", ward.group(1), ward))
        after, before = _AUTHORITY_AFTER.search(text), _AUTHORITY_BEFORE.search(text)
        if after or before:
            kind, name = (after.group(1), after.group(2)) if after else (before.group(2), before.group(1))
            out.append(_found(page, line, "local_authority", f"{_clean_value(name)} {_flat(kind).title()}", after or before))
        land = _LAND_NAME.search(text)
        if land:
            out.append(_found(page, line, "land_name", _clean_value(land.group(1)), land))
        scale = _SCALE.search(text)
        if scale:
            out.append(_found(page, line, "scale", f"1:{scale.group(1)}", scale, classification="NEEDS_REVIEW",
                              warnings=["The stated scale has not been checked against the drawing."]))

        earlier = list(_EARLIER_PLAN.finditer(text))
        for match in earlier:
            number = match.group(1) or match.group(3)
            dated = match.group(2) or match.group(4)
            out.append(_found(page, line, "earlier_plan_reference", f"{number} dated {dated}" if dated else number, match,
                              classification="NEEDS_REVIEW",
                              warnings=["A plan this document refers to; it is not this plan's own number or date."]))
        if not earlier and not re.search(r"\b(?:in|of|from|on)\s*$", previous, _FLAGS):
            for segment in text.split("\t"):
                own = _OWN_PLAN.match(segment)
                if own:
                    out.append(_found(page, line, "survey_plan_number", own.group(1)))
        dated = _SURVEY_DATE.search(text)
        if dated:
            out.append(_found(page, line, "survey_date", dated.group(1), dated))

        point = _COORDINATES.search(text)
        if point:
            latitude, longitude = float(point.group(1)), float(point.group(2))
            item = _found(page, line, "coordinates", f"{point.group(1)}, {point.group(2)}", point,
                          classification="NEEDS_REVIEW",
                          warnings=["Stated coordinates; their datum has not been verified."])
            if not (5.5 <= latitude <= 10.2 and 79.3 <= longitude <= 82.2):
                item.warnings.append("These coordinates are outside Sri Lanka.")
            out.append(item)

        for lot in _LOT_LABEL.finditer(text):
            token = lot.group(1)
            lead, tail = text[:lot.start()], text[lot.end():]
            if not LOT_TOKEN.match(token):
                continue
            if re.search(r"\b(?:of|in)\s*$", lead, _FLAGS) or re.match(r"\s*(?:in|of)\s+plan\b", tail, _FLAGS):
                continue
            out.append(_found(page, line, "lot_number", token, lot))
        previous = text
    return out


# ---------------------------------------------------------------- roads and drawing lettering

_ROAD_SEGMENT = re.compile(r"^(?:[A-Za-z .'-]{0,50}?\b)?(?:road|street|mawatha|veethy)(?:\s*\(\s*[A-Z.]{2,8}\s*\))?$", _FLAGS)
_LANE_SEGMENT = re.compile(r"^(?:[A-Za-z .'-]{0,40}\s)?lane$", _FLAGS)
_DIRECTION = re.compile(r"^(?:To|From|TO|FROM)\s+[A-Z][\w .'-]{2,50}$")
_FRONTAGE = re.compile(r"^(?:road\s+)?frontage\b[\w .,'()-]{0,60}$", _FLAGS)
_AUTHORITY = re.compile(r"\b(P\.?R\.?D\.?A\.?|R\.?D\.?A\.?)(?![A-Za-z])")
_DRAWING_LOT = re.compile(r"^(?i:lot)\s+(\d{1,4}[A-Z]?|[A-Z]\d{0,3})$")


def _lettering(page: PageLayout) -> list[Found]:
    out = []
    for line in page.lines:
        offset = 0
        for segment in line.text.split("\t"):
            start = line.text.index(segment, offset)
            offset = start + len(segment)
            text = segment.strip(" :.,;-")
            if not text:
                continue
            span = re.compile(re.escape(segment)).search(line.text, start)

            def add(key, value, **extra):
                extra.setdefault("classification", "NEEDS_REVIEW")
                out.append(_found(page, line, key, value, span, **extra))

            if re.search(r"\bstreet\s+line\b", text, _FLAGS):
                add("road_note", text, warnings=["A legend entry. It does not establish a setback or building line."])
            elif _FRONTAGE.match(text):
                add("road_note", text, warnings=[ROAD_WARNING])
            elif _DIRECTION.match(text):
                add("road_note", text, warnings=[ROAD_WARNING])
            elif _LANE_SEGMENT.match(text):
                add("access_lane", text, warnings=[ROAD_WARNING])
            elif _ROAD_SEGMENT.match(text):
                add("road", text, warnings=[ROAD_WARNING])
            authority = _AUTHORITY.search(text)
            if authority:
                add("road_authority", authority.group(1).replace(".", ""), warnings=[ROAD_WARNING])
            drawn = _DRAWING_LOT.match(text)
            if drawn:
                add("lot_number", drawn.group(1), origin="drawing")
    return out


def _collect(pages: tuple[PageLayout, ...]) -> list[Found]:
    found: list[Found] = []
    for page in pages:
        found += _from_tables(page)
    for page in pages:
        found += _labelled(page) + _lettering(page)
    _extent_in_words(pages, found)
    return found


# ---------------------------------------------------------------- merging

def _same(a: Found, b: Found) -> bool:
    if a.number is not None and b.number is not None:
        return abs(a.number - b.number) <= 0.005
    if a.canonical and b.canonical:
        return a.canonical == b.canonical
    return places.normalise(a.value) == places.normalise(b.value)


def _unique(items: list[Found]) -> list[Found]:
    kept: list[Found] = []
    for item in items:
        match = next((k for k in kept if _same(k, item)), None)
        if match is None:
            kept.append(item)
            continue
        match.evidence += [e for e in item.evidence if e not in match.evidence]
        match.warnings += [w for w in item.warnings if w not in match.warnings]
        if item.classification == "CONFLICTING":
            match.classification = "CONFLICTING"
    return kept


def _merge_lots(items: list[Found]) -> list[Found]:
    table = _unique([i for i in items if i.origin == "table"])
    labels = _unique([i for i in items if i.origin == "label"])
    drawn = _unique([i for i in items if i.origin == "drawing"])
    if len(table) > 1:
        return table
    stated = table + [l for l in labels if not any(_same(l, t) for t in table)]
    if stated:
        first = stated[0]
        if any(_same(l, first) for l in labels) and table:
            first.evidence.append("Matches a labelled lot reference.")
        for other in stated[1:]:
            first.conflict(f"The document also gives lot {other.value}.")
        if drawn:
            if any(_same(d, first) for d in drawn):
                first.evidence.append("Matches the lot label on the drawing.")
            else:
                first.warnings.append(f"The drawing is labelled lot {', '.join(d.value for d in drawn)}.")
        return [first]
    for item in drawn:
        item.warnings.append("Taken from a label on the drawing; no table or sentence states it.")
    return drawn


def _merge(found: list[Found]) -> dict[str, list[Found]]:
    grouped: dict[str, list[Found]] = {}
    for item in found:
        grouped.setdefault(item.key, []).append(item)
    lots = _merge_lots(grouped.get("lot_number", []))
    several = len(lots) > 1 and all(l.origin != "label" for l in lots)
    merged: dict[str, list[Found]] = {}
    for key, items in grouped.items():
        if key == "lot_number":
            merged[key] = lots
        elif key in REPEATABLE or (several and key.startswith("area_")):
            merged[key] = items if several and key.startswith("area_") else _unique(items)
        else:
            unique = _unique(sorted(items, key=lambda i: 0 if i.origin == "table" else 1))
            for other in unique[1:]:
                unique[0].conflict(f"The document also reads '{other.value}'.")
            merged[key] = unique[:1]
    if len(merged.get("lot_number", [])) > 1:
        for item in merged["lot_number"]:
            item.classification = "NEEDS_REVIEW"
    district, province = merged.get("district"), merged.get("province")
    if district and province and district[0].canonical and province[0].canonical \
            and places.province_of(district[0].canonical) != province[0].canonical:
        warning = f"{district[0].value} district is not in the {province[0].value} province."
        district[0].conflict(warning)
        province[0].conflict(warning)
    return {k: v for k, v in merged.items() if v}


def _add_ocr(text: dict[str, list[Found]], scanned: dict[str, list[Found]]) -> dict[str, list[Found]]:
    """OCR fills fields the text layer does not state. Where both state one and disagree, the text value stays and is
    marked as conflicting."""
    for key, items in scanned.items():
        present = text.get(key)
        if not present:
            text[key] = items
        elif key not in REPEATABLE and len(present) == 1 and len(items) == 1 and present[0].method != "OCR" \
                and items[0].origin != "drawing" and not _same(present[0], items[0]):
            present[0].conflict(f"OCR of the page reads '{items[0].value}'.")
    return text


def _calculate_area(fields: dict[str, list[Found]]) -> None:
    if fields.get("area_m2") or len(fields.get("lot_number", [])) > 1:
        return
    source, metres, basis = None, None, ""
    if fields.get("area_arp"):
        source = fields["area_arp"][0]
        acres, roods, perches = (float(p) for p in source.value.split("-"))
        metres = acres * ACRE_M2 + roods * ROOD_M2 + perches * PERCH_M2
        basis = f"{source.value} (acres-roods-perches)"
    else:
        for key, (name, factor) in M2_PER.items():
            if fields.get(key) and fields[key][0].number:
                source = fields[key][0]
                metres, basis = source.number * factor, f"{source.value} {name}(s)"
                break
    if source is None or not metres or metres <= 0:
        return
    value = round(metres, 4)
    item = replace(source, key="area_m2", value=f"{value:.4f}".rstrip("0").rstrip("."), number=value, unit="m2",
                   method="CALCULATED", classification="NEEDS_REVIEW", origin="calculated", evidence=[],
                   warnings=[f"Calculated from {basis} using the fixed definition (1 perch = {PERCH_M2} m²). "
                             "The document does not state square metres."])
    if source.classification == "CONFLICTING":
        item.conflict("The stated value it is calculated from is conflicting.")
    other = fields.get("area_hectares")
    if other and source.key != "area_hectares" and other[0].number \
            and abs(other[0].number * 10_000 - value) > max(1.0, value * 0.01):
        item.conflict(f"The hectare figure {other[0].value} does not agree.")
    fields["area_m2"] = [item]


def _reported_area(file_id: UUID, fields: dict[str, list[Found]]) -> ExtractedArea | None:
    if len(fields.get("lot_number", [])) > 1:
        return None
    stated_metres = fields.get("area_m2")
    if stated_metres and stated_metres[0].method != "CALCULATED":
        chosen, unit = stated_metres[0], "m2"
    elif fields.get("area_ft2"):
        chosen, unit = fields["area_ft2"][0], "ft2"
    elif stated_metres:
        chosen, unit = stated_metres[0], "m2"
    else:
        return None
    if chosen.number is None or chosen.number <= 0:
        return None
    return ExtractedArea(value=chosen.number, unit=unit, source=_source(file_id, chosen), review_status=_review(chosen))


def _source(file_id: UUID, item: Found) -> SourceReference:
    return SourceReference(file_id=file_id, page_number=item.page, reference_text=item.original[:500])


def _review(item: Found) -> str:
    return "UNREVIEWED" if item.method == "PDF_TEXT" and item.classification == "RELIABLE" else "REVIEW_REQUIRED"


def _public(item: Found) -> SurveyField:
    return SurveyField(key=item.key, value=item.value[:300], number=item.number, unit=item.unit,
                       canonical=item.canonical, original_text=item.original[:500], page_number=item.page,
                       method=item.method, region=item.region, classification=item.classification,
                       evidence=item.evidence[:8], warnings=item.warnings[:8])


def _page_texts(pages: tuple[PageLayout, ...]) -> tuple[PageText, ...]:
    return tuple(PageText(p.page_number, "\n".join(_flat(line.text) for line in p.lines)) for p in pages)


def _page_info(text: tuple[PageLayout, ...], scanned: tuple[PageLayout, ...]) -> list[PageInfo]:
    info: dict[int, PageInfo] = {}
    for layouts, source in ((text, "PDF_TEXT"), (scanned, "OCR")):
        for page in layouts:
            has = page.character_count > 0
            if page.page_number not in info or (info[page.page_number].text_source == "NONE" and has):
                previous = info.get(page.page_number)
                info[page.page_number] = PageInfo(
                    page_number=page.page_number, width=float(page.width or (previous.width if previous else 0)),
                    height=float(page.height or (previous.height if previous else 0)),
                    text_source=source if has else "NONE")
    return [info[n] for n in sorted(info)][:20]


def analyse(file_id: UUID, extraction_id: UUID, pages: tuple[PageLayout, ...],
            ocr_pages: tuple[PageLayout, ...] = (), measurements: list[ExtractedMeasurement] | None = None,
            notes: list[str] | None = None, plain_pages: tuple[PageLayout, ...] = ()) -> SurveyExtraction:
    fields = _merge(_collect(pages))
    if plain_pages:
        # The second text reader keeps line breaks, and turned lettering, that word positions can break apart.
        # It supplies a missing lot or area, and the lettering on the drawing.
        plain = _merge(_collect(plain_pages))
        for key, group in plain.items():
            if (key == "lot_number" or key.startswith("area_")) and key not in fields:
                fields[key] = group
            elif key in LETTERING:
                placed = {places.normalise(i.value): i.region for i in fields.get(key, [])}
                for item in group:
                    item.region = item.region or placed.get(places.normalise(item.value))
                fields[key] = group
    fields = _add_ocr(fields, _merge(_collect(ocr_pages)))
    _calculate_area(fields)

    if measurements is None:
        measurements = extract_boundary_lengths(file_id, _page_texts(pages))
    if not measurements and ocr_pages:
        measurements = [m.model_copy(update={"review_status": "REVIEW_REQUIRED"})
                        for m in extract_boundary_lengths(file_id, _page_texts(ocr_pages))]

    lots = fields.get("lot_number", [])
    lot = None
    if len(lots) == 1:
        lot = ExtractedTextValue(value=lots[0].value[:100], source=_source(file_id, lots[0]),
                                 review_status=_review(lots[0]))
    area = _reported_area(file_id, fields)
    items = [item for group in fields.values() for item in group]
    conflicted = any(item.classification == "CONFLICTING" for item in items)

    readable = any(page.character_count for page in (*pages, *ocr_pages))
    diagnostics = list(notes or [])
    if not items and not measurements:
        diagnostics.append(NO_TEXT if not readable else NOTHING_SUPPORTED)
    else:
        if not measurements:
            diagnostics.append("No labelled boundary measurements were found.")
        if len(lots) > 1:
            diagnostics.append(f"The document lists {len(lots)} lots ({', '.join(i.value for i in lots)}); "
                               "choose the lot that is your land.")
        elif lot is None:
            diagnostics.append("Lot reference was not found.")
        if area is None and len(lots) <= 1:
            diagnostics.append("Reported area was not found.")
        if conflicted:
            diagnostics.append("Some values disagree within the document; review them before use.")

    core = [group[0] for group in (fields.get("lot_number"), fields.get("area_m2") or fields.get("area_ft2")) if group]
    complete = lot is not None and area is not None and not conflicted \
        and all(item.method == "PDF_TEXT" for item in core)
    # Measurements alone are a result too (documents that state only boundary lengths).
    only_lengths = bool(measurements) and not items and not ocr_pages
    status = "COMPLETED" if complete or only_lengths else "NEEDS_REVIEW"
    if not items and not measurements:
        coverage = "NONE"
    elif complete and measurements:
        coverage = "COMPLETE"
    else:
        coverage = "PARTIAL"

    present = {key for key, group in fields.items() if group}
    if measurements:
        present.add("boundary_lengths")
    return SurveyExtraction(
        extraction_id=extraction_id, file_id=file_id, status=status, measurements=measurements[:200],
        lot_reference=lot, reported_area=area, diagnostics=diagnostics,
        fields=[_public(item) for item in items[:MAX_FIELDS]],
        not_detected=[key for key in EXPECTED if key not in present], coverage=coverage,
        pages=_page_info(pages, ocr_pages))
