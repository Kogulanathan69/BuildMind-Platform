"""Coordinate readable PDF text, local OCR where something is missing, and evidence-based survey extraction."""

from uuid import UUID

from app.survey import drawing, ocr
from app.survey.contracts import SurveyExtraction
from app.survey.intelligence import analyse
from app.survey.layout import PageLayout, layouts_from_ocr, layouts_from_text, poppler_layouts
from app.survey.measurement_extractor import extract_boundary_lengths
from app.survey.pdf_text_extractor import (
    PdfTextExtractionError,
    extract_pdf_page_text,
)

BLANK_PAGE_CHARACTERS = 12  # fewer printable characters than this: the page is a picture of a page
DRAWING_PAGES = 3
NO_TEXT_OCR = "No readable PDF text; OCR was attempted."


def _read_by_ocr(pdf_bytes: bytes, layouts: tuple[PageLayout, ...],
                 first: SurveyExtraction) -> tuple[tuple[PageLayout, ...], list[str]]:
    """OCR only what is missing: pictured pages always; other pages when the lot or the area is still unknown."""
    blank = [p.page_number for p in layouts if p.character_count < BLANK_PAGE_CHARACTERS]
    missing = "lot_number" in first.not_detected or "area_m2" in first.not_detected
    if not blank and not missing:
        return (), []
    all_blank = len(blank) == len(layouts)
    try:
        if all_blank:
            pages = ocr.ocr_pages(pdf_bytes, "application/pdf")
        else:
            wanted = [p.page_number for p in layouts] if missing else blank
            pages = ocr.ocr_pages(pdf_bytes, "application/pdf", pages=wanted[:ocr.MAX_PAGES])
    except ocr.OcrUnavailable:
        return (), ["Local OCR is not available; manual review is required."]
    except ocr.OcrFailed as error:
        return (), [str(error), "Manual review is required."]
    return layouts_from_ocr(pages), []


def extract_survey_document(
    file_id: UUID,
    extraction_id: UUID,
    pdf_bytes: bytes,
) -> SurveyExtraction:
    """Extract explicitly reported survey information from a PDF."""

    try:
        pages = extract_pdf_page_text(pdf_bytes)
    except (PdfTextExtractionError, ValueError) as exc:
        return _failed(file_id, extraction_id, str(exc))
    except Exception:  # a malformed file must fail closed, with a fixed message and no document content
        return _failed(file_id, extraction_id, "The PDF could not be read")

    positioned = poppler_layouts(pdf_bytes)
    plain = layouts_from_text(pages) if positioned else ()
    layouts = positioned or layouts_from_text(pages)
    measurements = extract_boundary_lengths(file_id, pages)
    first = analyse(file_id, extraction_id, layouts, measurements=measurements, plain_pages=plain)

    scanned, problems = _read_by_ocr(pdf_bytes, layouts, first)
    no_text = all(p.character_count < BLANK_PAGE_CHARACTERS for p in layouts)
    notes = ([NO_TEXT_OCR] if no_text else []) + problems
    if scanned:
        found = any(p.character_count for p in scanned)
        notes.append("Values were read by OCR and require manual review before use." if found
                     else "OCR found no supported labelled survey measurements or metadata; manual review is required.")
    result = analyse(file_id, extraction_id, layouts, scanned, measurements=measurements, notes=notes,
                     plain_pages=plain)
    if no_text:
        return result.model_copy(update={"status": "NEEDS_REVIEW"})
    return _with_drawing(result, pdf_bytes, positioned)


def _with_drawing(result: SurveyExtraction, pdf_bytes: bytes, layouts: tuple[PageLayout, ...]) -> SurveyExtraction:
    """Linework candidates are kept apart from fields and measurements: nothing in them is a boundary."""
    if not layouts:
        return result
    stated = next((f.value for f in result.fields if f.key == "scale"), None)
    extent = _extent_m2(result)
    chosen = None
    for layout in layouts[:DRAWING_PAGES]:
        found = drawing.analyse_drawing(pdf_bytes, layout.page_number, stated, layout, extent)
        chosen = chosen or found
        if found["dimensions"] or found["outline"]["status"] == "DRAFT_CLOSED":
            chosen = found
            break
    missing = list(result.not_detected)
    if chosen["north"]["status"] == "CANDIDATE" and "north" in missing:
        missing.remove("north")
    return result.model_copy(update={"drawing": chosen, "not_detected": missing})


def _extent_m2(result: SurveyExtraction) -> float | None:
    """The area the document reports, used only to cross-check which drawn shape is the parcel."""
    for key, factor in (("area_m2", 1.0), ("area_hectares", 10_000.0), ("area_perches", 25.29285264)):
        values = {f.value for f in result.fields if f.key == key}
        if len(values) == 1:
            try:
                metres = float(values.pop()) * factor
            except ValueError:
                continue
            if metres > 0:
                return metres
    return None


def _failed(file_id: UUID, extraction_id: UUID, message: str) -> SurveyExtraction:
    return SurveyExtraction(extraction_id=extraction_id, file_id=file_id, status="FAILED", diagnostics=[message],
                            coverage="NONE")
