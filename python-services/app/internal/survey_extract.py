"""Captain survey extraction route over the existing M2 extraction pipeline and extractors.

1. Integrity: the decoded bytes must match the declared SHA-256 and size; media type must be PDF/PNG/JPEG/TIFF/WebP.
2. PDFs use the pdf-text pipeline, which runs local OCR only for what the text layer does not give.
3. Images are read by local OCR (Tesseract). OCR-derived values are ALWAYS REVIEW_REQUIRED.
4. Nothing is inferred: no coordinates, bearings, CRS, units or polygon are invented; the result is evidence for
   review, not a legal survey determination.
"""
import base64
import binascii
import hashlib
import re
from typing import Annotated, Literal

from pydantic import Field, StrictInt

from app.geometry.footprint.contracts import ContractModel, NonNilUUID
from app.survey import ocr
from app.survey.contracts import SurveyExtraction
from app.survey.extraction_pipeline import extract_survey_document
from app.survey.intelligence import analyse
from app.survey.layout import layouts_from_ocr

SCHEMA = "captain-survey-extract/1"
MAX_FILE_BYTES = 6 * 1024 * 1024
MAX_MEASUREMENTS = 200
MAX_DIAGNOSTICS = 20


class SurveyExtractRequest(ContractModel):
    schemaVersion: Literal["captain-survey-extract/1"]
    extractionId: NonNilUUID
    fileId: NonNilUUID
    mediaType: Literal["application/pdf", "image/jpeg", "image/png", "image/tiff", "image/webp"]
    byteLength: Annotated[StrictInt, Field(gt=0, le=MAX_FILE_BYTES)]
    sha256: Annotated[str, Field(pattern=r"^[0-9a-f]{64}$")]
    contentBase64: Annotated[str, Field(min_length=4, max_length=(MAX_FILE_BYTES * 4) // 3 + 8)]


class IntegrityRejected(ValueError):
    pass


def _decode(request: SurveyExtractRequest) -> bytes:
    try:
        content = base64.b64decode(request.contentBase64, validate=True)
    except (binascii.Error, ValueError):
        raise IntegrityRejected("CONTENT_ENCODING_INVALID") from None
    if len(content) != request.byteLength or hashlib.sha256(content).hexdigest() != request.sha256:
        raise IntegrityRejected("CONTENT_INTEGRITY_MISMATCH")
    return content


def _ocr_extraction(request, content: bytes) -> SurveyExtraction:
    """A photographed or scanned image: everything comes from OCR and requires review."""
    try:
        pages = ocr.ocr_pages(content, request.mediaType)
    except ocr.OcrUnavailable:
        return SurveyExtraction(extraction_id=request.extractionId, file_id=request.fileId, status="NEEDS_REVIEW",
                                diagnostics=["Local OCR is not available; manual review is required."], coverage="NONE")
    except ocr.OcrFailed as error:
        return SurveyExtraction(extraction_id=request.extractionId, file_id=request.fileId, status="NEEDS_REVIEW",
                                diagnostics=[str(error), "Manual review is required."], coverage="NONE")
    result = analyse(request.fileId, request.extractionId, (), layouts_from_ocr(pages), measurements=[])
    found = bool(result.fields) or bool(result.measurements)
    note = ("Values were read by OCR and require manual review before use." if found
            else "OCR found no supported labelled survey measurements or metadata; manual review is required.")
    return result.model_copy(update={"status": "NEEDS_REVIEW", "diagnostics": [note, *result.diagnostics]})


def _used_ocr(result: SurveyExtraction) -> bool:
    if any(f.method == "OCR" for f in result.fields):
        return True
    return bool(result.pages) and not any(p.text_source == "PDF_TEXT" for p in result.pages)


def extract(request: SurveyExtractRequest) -> dict:
    content = _decode(request)
    if request.mediaType == "application/pdf":
        result = extract_survey_document(request.fileId, request.extractionId, content)
        method = "OCR" if _used_ocr(result) else "PDF_TEXT"
    else:
        method = "OCR"
        result = _ocr_extraction(request, content)
    payload = result.model_dump(mode="json")
    payload["measurements"] = payload["measurements"][:MAX_MEASUREMENTS]
    payload["diagnostics"] = [re.sub(r"[\x00-\x1f\x7f]", " ", d)[:300] for d in payload["diagnostics"][:MAX_DIAGNOSTICS]]
    return {"schemaVersion": SCHEMA, "method": method, "ocrLanguages": _reported_languages() if method == "OCR" else None,
            "extraction": payload}


def _reported_languages() -> str | None:
    """Installed OCR languages actually used (None when OCR is unavailable)."""
    try:
        return ocr.languages()
    except ocr.OcrUnavailable:
        return None
