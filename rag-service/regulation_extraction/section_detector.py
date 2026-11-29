"""Regulation clause and section boundary detector preserving exact character offsets."""

from __future__ import annotations

import re
from dataclasses import dataclass

from .document_loader import VerifiedDocument

_HEADING_RE = re.compile(
    r"(?m)^[ \t]*(?:"
    r"(?P<kw>Regulation|Section|Clause|Schedule|By-Law|Part)\s+(?P<kw_id>[A-Za-z0-9]+(?:[.\-][A-Za-z0-9]+)*(?:\([A-Za-z0-9]+\))?)"
    r"|(?P<num>\d{1,3}(?:\.\d{1,3}){0,2}(?:\([a-z0-9]+\))?)[.)]"
    r")[ \t]*(?P<title>[^\n]{0,160})"
)


@dataclass(frozen=True)
class DetectedSection:
    clause: str | None
    title: str
    page_number: int
    printed_page: str | None
    start_char: int
    end_char: int
    text: str


def detect_sections(document: VerifiedDocument, *, max_pages: int = 2000) -> list[DetectedSection]:
    """Identify numbered sections/clauses on each page while retaining exact substring slices."""
    sections: list[DetectedSection] = []
    for page in document.pages[:max_pages]:
        text = page.text
        matches = list(_HEADING_RE.finditer(text))
        if not matches:
            stripped = text.strip()
            if stripped:
                s = text.find(stripped)
                sections.append(
                    DetectedSection(
                        clause=None,
                        title="",
                        page_number=page.page_number,
                        printed_page=page.printed_page,
                        start_char=s,
                        end_char=s + len(stripped),
                        text=stripped,
                    )
                )
            continue

        for idx, match in enumerate(matches):
            start = match.start()
            end = matches[idx + 1].start() if idx + 1 < len(matches) else len(text)
            raw_slice = text[start:end]
            trimmed = raw_slice.rstrip()
            if not trimmed:
                continue
            clause = (
                f"{match.group('kw')} {match.group('kw_id')}"
                if match.group("kw")
                else f"Clause {match.group('num')}"
            )
            title = (match.group("title") or "").strip().rstrip(".:-")
            sections.append(
                DetectedSection(
                    clause=clause,
                    title=title,
                    page_number=page.page_number,
                    printed_page=page.printed_page,
                    start_char=start,
                    end_char=start + len(trimmed),
                    text=trimmed,
                )
            )
    return sections
