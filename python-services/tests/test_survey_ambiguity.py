from uuid import uuid4

from app.survey.extraction_pipeline import extract_survey_document
from app.survey.measurement_extractor import extract_boundary_lengths
from app.survey.page_text import PageText
from tests.test_survey_pdf_text_extractor import make_text_pdf


def test_conflicting_repeated_boundary_is_flagged_for_review():
    result = extract_boundary_lengths(
        uuid4(),
        (
            PageText(
                1,
                "North boundary length: 12 m\n"
                "North boundary distance: 14 m",
            ),
        ),
    )

    assert len(result) == 2
    assert [item.value for item in result] == [12.0, 14.0]
    assert all(item.review_status == "REVIEW_REQUIRED" for item in result)


def test_same_repeated_boundary_value_is_not_marked_conflicting():
    result = extract_boundary_lengths(
        uuid4(),
        (
            PageText(
                1,
                "North boundary length: 12 m\n"
                "North boundary distance: 12 m",
            ),
        ),
    )

    assert len(result) == 2
    assert all(item.review_status == "UNREVIEWED" for item in result)


def test_conflicting_boundary_units_require_review():
    result = extract_boundary_lengths(
        uuid4(),
        (
            PageText(
                1,
                "North boundary length: 12 m\n"
                "North boundary distance: 12 ft",
            ),
        ),
    )

    assert len(result) == 2
    assert all(item.review_status == "REVIEW_REQUIRED" for item in result)


def test_pipeline_marks_conflicting_measurements_for_manual_review():
    pdf_bytes = make_text_pdf(
        "Lot No: 12\n"
        "North boundary length: 12 m\n"
        "North boundary distance: 14 m"
    )

    result = extract_survey_document(
        file_id=uuid4(),
        extraction_id=uuid4(),
        pdf_bytes=pdf_bytes,
    )

    assert result.status == "NEEDS_REVIEW"
    assert len(result.measurements) == 2
    assert all(
        item.review_status == "REVIEW_REQUIRED"
        for item in result.measurements
    )
    assert any("Conflicting measurements" in item for item in result.diagnostics)
