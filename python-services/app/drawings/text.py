"""Text shaping and measurement for drawings (embedded, licensed fonts; Work Package 07 §7.3).

Fonts: Noto Sans (Latin, Greek, Cyrillic, symbols such as ² and °), Noto Sans Tamil and Noto Sans Sinhala, all
under the SIL Open Font License 1.1 (``fonts/OFL.txt``), static instances made from the upstream variable fonts.
Text is split into script runs, each run is shaped with HarfBuzz (complex-script reordering, conjuncts and mark
positioning for Tamil and Sinhala), and the resulting glyph ids and positions are what the PDF writer draws, so a
PDF never relies on viewer font substitution. Layout uses the same advances, so label boxes match the output.
"""
from __future__ import annotations

from dataclasses import dataclass
from functools import lru_cache
from pathlib import Path

FONT_DIR = Path(__file__).parent / "fonts"
FONTS = {
    "latin": "NotoSans-Regular.ttf",
    "latin-bold": "NotoSans-Bold.ttf",
    "tamil": "NotoSansTamil-Regular.ttf",
    "sinhala": "NotoSansSinhala-Regular.ttf",
}
FONT_LICENSE = "SIL Open Font License 1.1 (Noto fonts)"


def script_of(ch: str) -> str | None:
    cp = ord(ch)
    if 0x0B80 <= cp <= 0x0BFF:
        return "tamil"
    if 0x0D80 <= cp <= 0x0DFF or 0x111E0 <= cp <= 0x111FF:
        return "sinhala"
    if ch in " ‌‍":
        return None  # neutral: joins the surrounding run
    return "latin"


def runs(text: str, bold: bool = False) -> list[tuple[str, str]]:
    """[(font key, text)] in logical order; neutrals stay with the preceding run."""
    out: list[list[str]] = []
    for ch in text:
        s = script_of(ch)
        if s == "latin" and bold:
            s = "latin-bold"
        if out and (s is None or out[-1][0] == s or out[-1][0] is None):
            if out[-1][0] is None and s is not None:
                out[-1][0] = s
            out[-1][1] += ch
        else:
            out.append([s, ch])
    return [(k or ("latin-bold" if bold else "latin"), t) for k, t in out]


@dataclass(frozen=True)
class Glyph:
    font: str
    gid: int
    x: float  # offset from the run start, in em units of 1 (multiply by size)
    y: float
    advance: float
    text: str  # the characters this glyph stands for (first glyph of a cluster carries them; others empty)


@lru_cache(maxsize=None)
def _hb_font(key: str):
    import uharfbuzz as hb

    blob = hb.Blob.from_file_path(str(FONT_DIR / FONTS[key]))
    face = hb.Face(blob)
    font = hb.Font(face)
    return font, face.upem


@lru_cache(maxsize=4096)
def shape(text: str, bold: bool = False) -> tuple[Glyph, ...]:
    import uharfbuzz as hb

    glyphs: list[Glyph] = []
    pen = 0.0
    for key, run_text in runs(text, bold):
        font, upem = _hb_font(key)
        buf = hb.Buffer()
        buf.add_str(run_text)
        buf.guess_segment_properties()
        hb.shape(font, buf, {"kern": True, "liga": True})
        infos, positions = buf.glyph_infos, buf.glyph_positions
        clusters = sorted({i.cluster for i in infos})
        seen: set[int] = set()
        for info, pos in zip(infos, positions):
            c = info.cluster
            nxt = next((k for k in clusters if k > c), len(run_text))
            chars = run_text[c:nxt] if c not in seen else ""
            seen.add(c)
            glyphs.append(Glyph(key, info.codepoint, pen + pos.x_offset / upem, pos.y_offset / upem,
                                pos.x_advance / upem, chars))
            pen += pos.x_advance / upem
    return tuple(glyphs)


def width_em(text: str, bold: bool = False) -> float:
    return sum(g.advance for g in shape(text, bold))


def width(text: str, size: float, bold: bool = False) -> float:
    """Width of `text` at `size` (same unit as size)."""
    return width_em(text, bold) * size


@lru_cache(maxsize=None)
def ttfont(key: str):
    from fontTools.ttLib import TTFont

    return TTFont(str(FONT_DIR / FONTS[key]))
