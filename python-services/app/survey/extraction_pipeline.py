"""Coordinate readable PDF text and conservative survey extraction."""

from uuid import UUID

from app.survey.contracts import SurveyExtraction
from app.survey.measurement_extractor import extract_boundary_lengths
from app.survey.metadata_extractor import (
    extract_lot_reference,
    extract_reported_area,
)
from app.survey.pdf_text_extractor import (
    PdfTextExtractionError,
    extract_pdf_page_text,
)


def extract_survey_document(
    file_id: UUID,
    extraction_id: UUID,
    pdf_bytes: bytes,
) -> SurveyExtraction:
    """Extract explicitly reported survey information from a readable PDF."""

    try:
        pages = extract_pdf_page_text(pdf_bytes)
    except (PdfTextExtractionError, ValueError) as exc:
        return SurveyExtraction(
            extraction_id=extraction_id,
            file_id=file_id,
            status="FAILED",
            diagnostics=[str(exc)],
        )

    measurements = extract_boundary_lengths(file_id, pages)
    lot_reference = extract_lot_reference(file_id, pages)
    reported_area = extract_reported_area(file_id, pages)

    has_readable_text = any(
        any(char.isprintable() and not char.isspace() for char in page.text)
        for page in pages
    )

    has_ambiguous_measurements = any(
        item.review_status == "REVIEW_REQUIRED"
        for item in measurements
    )
    has_ambiguous_lot_reference = (
        lot_reference is not None
        and lot_reference.review_status == "REVIEW_REQUIRED"
    )
    has_ambiguous_reported_area = (
        reported_area is not None
        and reported_area.review_status == "REVIEW_REQUIRED"
    )

    if not has_readable_text:
        status = "NEEDS_REVIEW"
        diagnostics = [
            "No readable text was found. Scanned documents require OCR or manual review."
        ]
    elif (
        has_ambiguous_measurements
        or has_ambiguous_lot_reference
        or has_ambiguous_reported_area
    ):
        status = "NEEDS_REVIEW"
        diagnostics = []
        if has_ambiguous_measurements:
            diagnostics.append(
                "Conflicting measurements were found for the same boundary. Manual review is required."
            )
        if has_ambiguous_lot_reference:
            diagnostics.append(
                "Conflicting lot references were found. Manual review is required."
            )
        if has_ambiguous_reported_area:
            diagnostics.append(
                "Conflicting reported areas or units were found. Manual review is required."
            )
    elif not measurements and lot_reference is None and reported_area is None:
        status = "NEEDS_REVIEW"
        diagnostics = [
            "No supported labelled survey measurements or metadata were found. OCR may be required for scanned documents; otherwise manual review is needed."
        ]
    else:
        status = "COMPLETED"
        diagnostics = []

        if not measurements:
            diagnostics.append("No labelled boundary measurements were found.")

        if lot_reference is None:
            diagnostics.append("Lot reference was not found.")

        if reported_area is None:
            diagnostics.append("Reported area was not found.")

    return SurveyExtraction(
        extraction_id=extraction_id,
        file_id=file_id,
        status=status,
        measurements=measurements,
        lot_reference=lot_reference,
        reported_area=reported_area,
        diagnostics=diagnostics,
    )
