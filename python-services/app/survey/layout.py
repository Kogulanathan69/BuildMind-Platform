"""Words with page positions, and the lines they form.

PDF words come from Poppler's ``pdftotext -bbox-layout`` (run in the same sandbox as OCR); OCR words come from
Tesseract. Plain page text without positions is still accepted, so labelled sentences are read either way, but
tables are only read when positions are known.
"""
import os
import tempfile
import xml.etree.ElementTree as ElementTree
from dataclasses import dataclass
from statistics import median

from app.survey import ocr
from app.survey.page_text import PageText

MAX_WORDS_PER_PAGE = 20_000


@dataclass(frozen=True, slots=True)
class Word:
    text: str
    x0: float
    y0: float
    x1: float
    y1: float
    confidence: float | None = None

    @property
    def cx(self) -> float:
        return (self.x0 + self.x1) / 2

    @property
    def cy(self) -> float:
        return (self.y0 + self.y1) / 2

    @property
    def height(self) -> float:
        return self.y1 - self.y0


@dataclass(frozen=True, slots=True)
class Line:
    words: tuple[Word, ...]
    positioned: bool = True

    @property
    def cy(self) -> float:
        return median(w.cy for w in self.words)

    @property
    def height(self) -> float:
        return median(w.height for w in self.words)

    @property
    def text(self) -> str:
        """Words joined by a space, or by a TAB where the gap is wide enough to separate two columns."""
        out = [self.words[0].text]
        for before, word in zip(self.words, self.words[1:]):
            gap = word.x0 - before.x1
            out.append(("\t" if self.positioned and gap > max(1.6 * self.height, 12) else " ") + word.text)
        return "".join(out)

    def segments(self) -> list[tuple[Word, ...]]:
        groups = [[self.words[0]]]
        for before, word in zip(self.words, self.words[1:]):
            if self.positioned and word.x0 - before.x1 > max(1.6 * self.height, 12):
                groups.append([])
            groups[-1].append(word)
        return [tuple(g) for g in groups]


@dataclass(frozen=True, slots=True)
class PageLayout:
    page_number: int
    width: float
    height: float
    lines: tuple[Line, ...]
    method: str = "PDF_TEXT"
    positioned: bool = True
    turn: int = 0  # degrees the source page was turned clockwise to read it

    @property
    def character_count(self) -> int:
        return sum(len(w.text) for line in self.lines for w in line.words)

    def region(self, words) -> list[float] | None:
        """Normalised [x0, y0, x1, y1] of some words on this page; None when positions are unknown."""
        words = list(words)
        if not self.positioned or not words or self.width <= 0 or self.height <= 0:
            return None
        box = (min(w.x0 for w in words) / self.width, min(w.y0 for w in words) / self.height,
               max(w.x1 for w in words) / self.width, max(w.y1 for w in words) / self.height)
        x0, y0, x1, y1 = box
        # Report the region on the page as it is displayed, not on the turned copy that was read.
        if self.turn == 90:
            x0, y0, x1, y1 = y0, 1 - x1, y1, 1 - x0
        elif self.turn == 180:
            x0, y0, x1, y1 = 1 - x1, 1 - y1, 1 - x0, 1 - y0
        elif self.turn == 270:
            x0, y0, x1, y1 = 1 - y1, x0, 1 - y0, x1
        return [round(min(1.0, max(0.0, v)), 5) for v in (x0, y0, x1, y1)]


def group_lines(words: list[Word]) -> tuple[Line, ...]:
    """Words whose centres share a height form one line. Vertical lettering stays on its own."""
    flat = [w for w in words if not (w.height > 2 * (w.x1 - w.x0) and len(w.text) > 2)]
    upright = {id(w) for w in flat}
    rows: list[list[Word]] = []
    for word in sorted(flat, key=lambda w: (w.cy, w.x0)):
        row = rows[-1] if rows else None
        if row and abs(word.cy - median(w.cy for w in row)) <= 0.6 * min(word.height, median(w.height for w in row)):
            row.append(word)
        else:
            rows.append([word])
    rows.extend([w] for w in words if id(w) not in upright)
    lines = [Line(tuple(sorted(row, key=lambda w: w.x0))) for row in rows]
    return tuple(sorted(lines, key=lambda line: (line.cy, line.words[0].x0)))


def layouts_from_text(pages: tuple[PageText, ...], method: str = "PDF_TEXT") -> tuple[PageLayout, ...]:
    layouts = []
    for page in pages:
        lines = []
        for row, raw in enumerate(page.text.splitlines()):
            words, offset = [], 0
            for token in raw.split():
                offset = raw.index(token, offset)
                words.append(Word(token, offset, row * 12.0, offset + len(token), row * 12.0 + 10))
                offset += len(token)
            if words:
                lines.append(Line(tuple(words), positioned=False))
        layouts.append(PageLayout(page.page_number, 0, 0, tuple(lines), method, positioned=False))
    return tuple(layouts)


def layouts_from_ocr(pages: tuple[PageText, ...]) -> tuple[PageLayout, ...]:
    """OCR pages with word boxes keep their positions; text-only results are read as plain lines."""
    result = []
    for page in pages:
        words = [Word(*item) for item in getattr(page, "words", ()) or ()]
        if words:
            width, height = page.size
            result.append(PageLayout(page.page_number, width, height, group_lines(words), "OCR",
                                     turn=getattr(page, "turn", 0)))
        else:
            result.extend(layouts_from_text((page,), "OCR"))
    return tuple(result)


def poppler_layouts(pdf_bytes: bytes, max_pages: int = ocr.MAX_PAGES) -> tuple[PageLayout, ...] | None:
    """Positioned words of the PDF text layer, or None when Poppler is unavailable or cannot read the file."""
    import shutil
    if shutil.which("pdftotext") is None:
        return None
    try:
        with tempfile.TemporaryDirectory(prefix="bm-text-") as work:
            os.chmod(work, 0o700)
            source, target = os.path.join(work, "document.pdf"), os.path.join(work, "words.html")
            with open(source, "wb") as handle:
                handle.write(pdf_bytes)
            done = ocr.sandboxed_run(["pdftotext", "-bbox-layout", "-f", "1", "-l", str(max_pages), source, target],
                                     work, 30)
            if done.returncode != 0 or not os.path.exists(target) or os.path.getsize(target) > 20 * 1024 * 1024:
                return None
            root = ElementTree.parse(target).getroot()
    except (ocr.OcrUnavailable, OSError, ElementTree.ParseError, TimeoutError, ValueError):
        return None
    except Exception:  # subprocess timeouts and the like: the text layer is then read without positions
        return None
    layouts = []
    for number, page in enumerate((e for e in root.iter() if e.tag.endswith("page")), start=1):
        words = []
        for node in (e for e in page.iter() if e.tag.endswith("word")):
            if node.text and node.text.strip() and len(words) < MAX_WORDS_PER_PAGE:
                words.append(Word(node.text.strip(), float(node.get("xMin")), float(node.get("yMin")),
                                  float(node.get("xMax")), float(node.get("yMax"))))
        layouts.append(PageLayout(number, float(page.get("width")), float(page.get("height")), group_lines(words)))
    return tuple(layouts)
