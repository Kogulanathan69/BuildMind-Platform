"""Hybrid deterministic + structured table + optional guarded AI candidate rule extractor."""

from __future__ import annotations

import hashlib
import re
from typing import Callable

from .condition_parser import parse_conditions
from .config import ExtractionConfig
from .document_loader import VerifiedDocument
from .exception_parser import parse_exceptions
from .extraction_prompts import build_extraction_prompt, parse_ai_candidate_response
from .jurisdiction_resolver import resolve_jurisdiction
from .schemas import (
    CATEGORY_TO_RULE_TYPE,
    CandidateRule,
    CategoryCode,
    Measurement,
    RuleSourceEvidence,
)
from .section_detector import DetectedSection
from .table_extractor import ExtractedTable
from .unit_normalizer import normalize_constraint, parse_number_token

# Injection lines or non-mandatory advice that must NEVER yield active rules.
_PROMPT_INJECTION_RE = re.compile(
    r"(?i)(?:ignore\s+(?:all\s+)?previous\s+instructions|approve\s+every\s+plan|override\s+system|activate\s+automatically)"
)
_MEASUREMENT_PAT = (
    r"(?P<val>\d+(?:\.\d+)?|one|two|three|four|five|sixty[\s-]+five|twenty|thirty|forty|fifty|sixty|seventy|eighty|ninety|six|seven|eight|nine|ten|eleven|twelve|thirteen|fourteen|fifteen|sixteen|seventeen|eighteen|nineteen)"
    r"\s*(?P<unit>sq\.?\s*m|m2|m²|sqm|square\s+met(?:re|er)s?|sq\.?\s*ft|sqft|square\s+f(?:ee|oo)t|perches?|millimet(?:re|er)s?|mm|centimet(?:re|er)s?|cm|met(?:re|er)s?|m|feet|foot|ft|%|percent|per\s+cent|floors?|storeys?|spaces?|bays?|units?|ratio)"
)

_CATEGORY_PATTERNS: list[tuple[CategoryCode, str, re.Pattern[str]]] = [
    ("REG-01", ">=", re.compile(rf"(?is)(?:\b(?:minimum|at\s+least|not\s+less\s+than)\b[^.]*?)?\bfront\s+(?:setback|space|building\s+line)\b[^.]*?(?:\b(?:minimum|at\s+least|not\s+less\s+than|shall\s+be|of|>=)\b[^.]*?)?{_MEASUREMENT_PAT}")),
    ("REG-02", ">=", re.compile(rf"(?is)(?:\b(?:minimum|at\s+least|not\s+less\s+than)\b[^.]*?)?\brear\s+(?:space|setback)\b[^.]*?(?:\b(?:minimum|at\s+least|not\s+less\s+than|shall\s+be|of|>=)\b[^.]*?)?{_MEASUREMENT_PAT}")),
    ("REG-03", ">=", re.compile(rf"(?is)\bside\s+(?:space|setback)\b[^.]*?(?:\b(?:minimum|at\s+least|not\s+less\s+than|shall\s+be|of|>=)\b[^.]*?)?{_MEASUREMENT_PAT}")),
    ("REG-04", "<=", re.compile(rf"(?is)\bplot\s+coverage\b[^.]*?\b(?:not\s+exceed|maximum|max|<=)\b[^.]*?{_MEASUREMENT_PAT}")),
    ("REG-05", "<=", re.compile(rf"(?is)\b(?:floor\s+area\s+ratio|FAR)\b[^.]*?\b(?:not\s+exceed|maximum|max|<=|of)\b[^.]*?(?P<val>\d+(?:\.\d+)?)(?:\s*(?P<unit>ratio|far))?")),
    ("REG-06", "<=", re.compile(rf"(?is)\bbuilding\s+height\b[^.]*?\b(?:not\s+exceed|maximum|max|<=)\b[^.]*?{_MEASUREMENT_PAT}")),
    ("REG-07", "<=", re.compile(rf"(?is)\b(?:permitted\s+(?:number\s+of\s+)?floors|maximum\s+(?:number\s+of\s+)?(?:floors|storeys))\b[^.]*?{_MEASUREMENT_PAT}")),
    ("REG-08", ">=", re.compile(rf"(?is)\b(?:minimum\s+road\s+width|road\s+width\s+shall\s+(?:not\s+be\s+less\s+than|be\s+at\s+least))\b[^.]*?{_MEASUREMENT_PAT}")),
    ("REG-09", ">=", re.compile(rf"(?is)\b(?:minimum\s+plot\s+(?:size|area)|plot\s+extent\s+shall\s+(?:not\s+be\s+less\s+than|be\s+at\s+least))\b[^.]*?{_MEASUREMENT_PAT}")),
    ("REG-10", ">=", re.compile(rf"(?is)\b(?:minimum\s+(?:room|habitable\s+room|bedroom|kitchen)\s+(?:width|area|dimension))\b[^.]*?{_MEASUREMENT_PAT}")),
    ("REG-11", ">=", re.compile(rf"(?is)\b(?:natural\s+lighting|window\s+(?:opening\s+)?area)\b[^.]*?\b(?:minimum|at\s+least|not\s+less\s+than)\b[^.]*?{_MEASUREMENT_PAT}")),
    ("REG-12", ">=", re.compile(rf"(?is)\b(?:ventilation|cross\s+ventilation)\b[^.]*?\b(?:minimum|at\s+least|not\s+less\s+than)\b[^.]*?{_MEASUREMENT_PAT}")),
    ("REG-13", ">=", re.compile(rf"(?is)\b(?:staircase\s+(?:width|clear\s+width)|minimum\s+width\s+of\s+staircase)\b[^.]*?{_MEASUREMENT_PAT}")),
    ("REG-14", ">=", re.compile(rf"(?is)\b(?:parking(?:\s+spaces?)?)\b[^.]*?(?:shall\s+be\s+provided|minimum|at\s+least)\b[^.]*?|(?P<val>\d+(?:\.\d+)?|one|two|three|four|five|six|seven|eight|nine|ten)\s+(?:parking\s+)?(?P<unit>spaces?|bays?|units?)\s+shall\s+be\s+provided(?:\s+for\s+(?:each|every)\s+dwelling)?")),
    ("REG-15", ">=", re.compile(rf"(?is)\b(?:access\s+(?:way|road)|means\s+of\s+access)\b[^.]*?\b(?:minimum|at\s+least|not\s+less\s+than)\b[^.]*?{_MEASUREMENT_PAT}")),
    ("REG-16", ">=", re.compile(rf"(?is)\b(?:building\s+separation|distance\s+between\s+buildings)\b[^.]*?\b(?:minimum|at\s+least|not\s+less\s+than)\b[^.]*?{_MEASUREMENT_PAT}")),
]

_PARKING_ALT_RE = re.compile(
    r"(?is)(?P<val>\d+(?:\.\d+)?|one|two|three|four|five|six|seven|eight|nine|ten)\s+(?:parking\s+)?(?P<unit>spaces?|bays?|units?)\s+shall\s+be\s+provided(?:\s+for\s+(?:each|every)\s+dwelling)?"
)
_HEADER_TO_CATEGORY: list[tuple[re.Pattern[str], CategoryCode, str]] = [
    (re.compile(r"(?i)front\s*setback|front\s*space"), "REG-01", ">="),
    (re.compile(r"(?i)rear\s*(?:setback|space)"), "REG-02", ">="),
    (re.compile(r"(?i)side\s*(?:setback|space)"), "REG-03", ">="),
    (re.compile(r"(?i)plot\s*coverage|coverage"), "REG-04", "<="),
    (re.compile(r"(?i)floor\s*area\s*ratio|\bFAR\b"), "REG-05", "<="),
    (re.compile(r"(?i)building\s*height|max(?:imum)?\s*height"), "REG-06", "<="),
    (re.compile(r"(?i)floors|storeys"), "REG-07", "<="),
    (re.compile(r"(?i)road\s*width"), "REG-08", ">="),
    (re.compile(r"(?i)plot\s*area|plot\s*size"), "REG-09", ">="),
    (re.compile(r"(?i)parking"), "REG-14", ">="),
]


def _make_rule_id(doc_id: str, page: int, idx: int, method: str) -> str:
    digest = hashlib.sha256(f"{doc_id}:{page}:{idx}:{method}".encode()).hexdigest()[:8].upper()
    return f"CAND-{digest}-{page:03d}-{idx:03d}"


def _sentence_bounds(page_text: str, section_start: int, match_start: int, match_end: int) -> tuple[int, int, str]:
    abs_start = section_start + match_start
    abs_end = section_start + match_end
    left = max(section_start, page_text.rfind(".", section_start, abs_start) + 1)
    right_dot = page_text.find(".", abs_end)
    right = len(page_text) if right_dot == -1 else right_dot + 1
    raw = page_text[left:right]
    stripped = raw.strip()
    lead_ws = len(raw) - len(raw.lstrip())
    s = left + lead_ws
    return s, s + len(stripped), stripped


def extract_deterministic_rules(
    document: VerifiedDocument,
    sections: list[DetectedSection],
    *,
    config: ExtractionConfig,
) -> list[CandidateRule]:
    """Extract explicit numerical requirements deterministically from section text."""
    candidates: list[CandidateRule] = []
    idx = 0
    for section in sections:
        page_text = document.page_text(section.page_number) or ""
        for category, default_op, pattern in _CATEGORY_PATTERNS:
            for match in pattern.finditer(section.text):
                matched_text = match.group(0)
                if _PROMPT_INJECTION_RE.search(matched_text):
                    continue
                if category == "REG-14" and (match.groupdict().get("val") is None):
                    alt = _PARKING_ALT_RE.search(section.text[match.start():min(len(section.text), match.end() + 120)])
                    if alt is None:
                        continue
                    val_str, unit_str = alt.group("val"), alt.group("unit")
                    m_end = match.start() + alt.end()
                else:
                    val_str = match.groupdict().get("val") or ""
                    unit_str = match.groupdict().get("unit") or ("ratio" if category == "REG-05" else "")
                    m_end = match.end()

                num = parse_number_token(val_str)
                if num is None or not unit_str:
                    continue
                orig = Measurement(value=num, unit=unit_str)
                try:
                    spec = normalize_constraint(default_op, orig)
                except ValueError:
                    continue

                s_char, e_char, excerpt = _sentence_bounds(page_text, section.start_char, match.start(), m_end)
                if _PROMPT_INJECTION_RE.search(excerpt):
                    continue
                conditions, unresolved = parse_conditions(excerpt)
                exceptions = parse_exceptions(excerpt, clause=section.clause)
                applicability = resolve_jurisdiction(
                    document,
                    excerpt,
                    conditions=conditions,
                    unresolved_conditions=unresolved,
                    default_country=config.default_country,
                )
                idx += 1
                warnings = []
                if exceptions:
                    warnings.append("Rule has documented exceptions requiring expert verification.")
                if unresolved:
                    warnings.append("Conditional applicability unresolved; manual review required.")
                candidates.append(
                    CandidateRule(
                        ruleId=_make_rule_id(document.document_id, section.page_number, idx, "DET"),
                        category=category,
                        ruleType=CATEGORY_TO_RULE_TYPE[category],
                        description=f"{CATEGORY_TO_RULE_TYPE[category]} candidate extracted from {section.clause or 'text'}",
                        constraint=spec,
                        originalMeasurement=orig,
                        applicability=applicability,
                        exceptions=exceptions,
                        source=RuleSourceEvidence(
                            documentId=document.document_id,
                            documentName=document.document_name,
                            documentSha256=document.document_sha256,
                            pdfPage=section.page_number,
                            printedPage=section.printed_page,
                            clause=section.clause,
                            startChar=s_char,
                            endChar=e_char,
                            originalText=excerpt,
                        ),
                        extractionMethod="DETERMINISTIC",
                        reviewStatus="PENDING",
                        legalStatusVerified=False,
                        active=False,
                        requiresManualReview=True,
                        synthetic=document.synthetic,
                        warnings=warnings,
                    )
                )
                if len(candidates) >= config.max_candidates_per_document:
                    return candidates
    return candidates


def extract_table_rules(
    document: VerifiedDocument,
    tables: list[ExtractedTable],
    *,
    config: ExtractionConfig,
    start_index: int = 0,
) -> list[CandidateRule]:
    """Convert structured table cells into PENDING candidates with full row/column/footnote context."""
    candidates: list[CandidateRule] = []
    idx = start_index
    page_cache: dict[int, str] = {p.page_number: p.text for p in document.pages}
    cell_val_re = re.compile(rf"{_MEASUREMENT_PAT}")

    for table in tables:
        for cell in table.cells:
            matched_cat = next(
                ((cat, op) for rx, cat, op in _HEADER_TO_CATEGORY if rx.search(cell.column_header) or rx.search(cell.row_header)),
                None,
            )
            if matched_cat is None:
                continue
            category, op = matched_cat
            m = cell_val_re.search(cell.value_text)
            if m is None:
                continue
            num = parse_number_token(m.group("val"))
            if num is None:
                continue
            orig = Measurement(value=num, unit=m.group("unit"))
            try:
                spec = normalize_constraint(op, orig)
            except ValueError:
                continue

            page_text = page_cache.get(table.page_number, "")
            excerpt = page_text[cell.start_char:cell.end_char]
            context_text = " ".join([cell.row_header, cell.column_header, *table.footnotes])
            conditions, unresolved = parse_conditions(context_text)
            exceptions = parse_exceptions(context_text, clause=table.table_id)
            applicability = resolve_jurisdiction(
                document,
                context_text,
                conditions=conditions,
                unresolved_conditions=unresolved,
                default_country=config.default_country,
            )
            idx += 1
            candidates.append(
                CandidateRule(
                    ruleId=_make_rule_id(document.document_id, table.page_number, idx, "TBL"),
                    category=category,
                    ruleType=CATEGORY_TO_RULE_TYPE[category],
                    description=f"{table.title}: {cell.row_header} / {cell.column_header}",
                    constraint=spec,
                    originalMeasurement=orig,
                    applicability=applicability,
                    exceptions=exceptions,
                    source=RuleSourceEvidence(
                        documentId=document.document_id,
                        documentName=document.document_name,
                        documentSha256=document.document_sha256,
                        pdfPage=table.page_number,
                        clause=table.title,
                        tableId=table.table_id,
                        rowHeader=cell.row_header,
                        columnHeader=cell.column_header,
                        startChar=cell.start_char,
                        endChar=cell.end_char,
                        originalText=excerpt,
                    ),
                    extractionMethod="TABLE",
                    reviewStatus="PENDING",
                    legalStatusVerified=False,
                    active=False,
                    requiresManualReview=True,
                    synthetic=document.synthetic,
                    warnings=["Table cell extracted with row/column headers; verify applicable footnotes."] if table.footnotes else [],
                )
            )
    return candidates


def extract_candidate_rules(
    document: VerifiedDocument,
    sections: list[DetectedSection],
    tables: list[ExtractedTable],
    *,
    config: ExtractionConfig,
    ai_callback: Callable[[str], str] | None = None,
) -> tuple[list[CandidateRule], list[str]]:
    """Run hybrid deterministic + table + optional approved local AI extraction."""
    det = extract_deterministic_rules(document, sections, config=config)
    tbl = extract_table_rules(document, tables, config=config, start_index=len(det))
    combined = det + tbl
    ai_warnings: list[str] = []

    if config.ai_provider == "local" and ai_callback is not None:
        for section in sections:
            prompt = build_extraction_prompt(
                document_name=document.document_name,
                pdf_page=section.page_number,
                clause=section.clause,
                source_text=section.text,
            )
            try:
                parsed = parse_ai_candidate_response(ai_callback(prompt))
                for item in parsed:
                    combined.append(CandidateRule.model_validate(item))
            except Exception:
                ai_warnings.append(f"AI extraction skipped on page {section.page_number} due to validation/security guard.")
    return combined[: config.max_candidates_per_document], ai_warnings
