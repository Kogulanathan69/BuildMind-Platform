"""Structured table extractor preserving headers, rows, columns, footnotes, and source offsets."""

from __future__ import annotations

import re
from dataclasses import dataclass, field

from .document_loader import VerifiedDocument

_PIPE_SEPARATOR_RE = re.compile(r"^\s*\|?(?:\s*:?-{2,}:?\s*\|)+\s*:?-{0,}:?\s*\|?\s*$")
_TABLE_TITLE_RE = re.compile(r"(?i)^\s*(table\s+[a-z0-9.\-]+(?:\s*[:.\-]\s*.*)?)$")
_FOOTNOTE_RE = re.compile(r"(?i)^\s*(?:note|notes|\*+|footnote)\s*[:.]?\s*(.+)$")


@dataclass(frozen=True)
class TableCell:
    row_index: int
    row_header: str
    column_header: str
    value_text: str
    start_char: int
    end_char: int


@dataclass(frozen=True)
class ExtractedTable:
    table_id: str
    title: str
    page_number: int
    column_headers: tuple[str, ...]
    cells: tuple[TableCell, ...]
    footnotes: tuple[str, ...] = field(default_factory=tuple)
    raw_text: str = ""
    start_char: int = 0
    end_char: int = 0


def _split_pipe_row(line: str) -> list[str]:
    stripped = line.strip()
    if stripped.startswith("|"):
        stripped = stripped[1:]
    if stripped.endswith("|"):
        stripped = stripped[:-1]
    return [cell.strip() for cell in stripped.split("|")]


def _line_spans(text: str) -> list[tuple[str, int, int]]:
    spans: list[tuple[str, int, int]] = []
    offset = 0
    for line in text.splitlines(keepends=True):
        body = line.rstrip("\r\n")
        spans.append((body, offset, offset + len(body)))
        offset += len(line)
    return spans


def extract_tables(document: VerifiedDocument, *, max_rows: int = 500) -> list[ExtractedTable]:
    """Extract pipe-formatted or multi-column tables without losing row/column/footnote context."""
    tables: list[ExtractedTable] = []
    for page in document.pages:
        spans = _line_spans(page.text)
        idx = 0
        table_num = 0
        while idx < len(spans):
            line, line_start, _ = spans[idx]
            if line.count("|") < 2:
                idx += 1
                continue

            # Optional preceding table title line.
            title = ""
            if idx > 0 and _TABLE_TITLE_RE.match(spans[idx - 1][0]):
                title = spans[idx - 1][0].strip()

            block_lines: list[tuple[str, int, int]] = []
            while idx < len(spans) and spans[idx][0].count("|") >= 2:
                block_lines.append(spans[idx])
                idx += 1

            data_rows: list[tuple[list[str], int, int]] = []
            for row_text, r_start, r_end in block_lines:
                if _PIPE_SEPARATOR_RE.match(row_text):
                    continue
                cells = _split_pipe_row(row_text)
                if cells:
                    data_rows.append((cells, r_start, r_end))

            if len(data_rows) < 2:
                continue

            headers = tuple(h for h in data_rows[0][0])
            if len(headers) < 2 or not any(headers):
                continue

            footnotes: list[str] = []
            while idx < len(spans):
                fn_match = _FOOTNOTE_RE.match(spans[idx][0])
                if not fn_match:
                    break
                footnotes.append(spans[idx][0].strip())
                idx += 1

            table_num += 1
            table_id = f"P{page.page_number}-T{table_num}"
            block_end = block_lines[-1][2]
            extracted_cells: list[TableCell] = []
            for row_idx, (row_vals, r_start, r_end) in enumerate(data_rows[1 : 1 + max_rows], start=1):
                row_header = row_vals[0].strip() if row_vals else ""
                if not row_header:
                    # Refuse contextless numerical cell without row heading.
                    continue
                for col_idx in range(1, min(len(headers), len(row_vals))):
                    col_header = headers[col_idx].strip()
                    val = row_vals[col_idx].strip()
                    if not col_header or not val:
                        continue
                    extracted_cells.append(
                        TableCell(
                            row_index=row_idx,
                            row_header=row_header,
                            column_header=col_header,
                            value_text=val,
                            start_char=r_start,
                            end_char=r_end,
                        )
                    )

            if extracted_cells:
                tables.append(
                    ExtractedTable(
                        table_id=table_id,
                        title=title or f"Table {table_num} (Page {page.page_number})",
                        page_number=page.page_number,
                        column_headers=headers,
                        cells=tuple(extracted_cells),
                        footnotes=tuple(footnotes),
                        raw_text=page.text[line_start:block_end],
                        start_char=line_start,
                        end_char=block_end,
                    )
                )
    return tables
