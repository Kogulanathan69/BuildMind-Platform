"""Internal route: one page of a stored survey PDF as a PNG, for the viewer's zoom, rotation and highlights.

The document is checked against its declared size and SHA-256 first, rendered by Poppler in the same sandbox as OCR
(no network, resource limits, private temporary directory) and bounded in size. Nothing is stored or logged.
"""
import base64
import binascii
import hashlib
import io
import os
import struct
import tempfile
from typing import Annotated, Literal

from pydantic import Field, StrictInt
from pypdf import PdfReader

from app.geometry.footprint.contracts import ContractModel
from app.survey import ocr

SCHEMA = "captain-survey-page/1"
MAX_FILE_BYTES = 6 * 1024 * 1024
MAX_PNG_BYTES = 2_500_000
SIDES = (1800, 1300, 900)  # pixels of the long side, tried in turn until the image is small enough


class IntegrityRejected(ValueError):
    pass


class SurveyPageRequest(ContractModel):
    schemaVersion: Literal["captain-survey-page/1"]
    mediaType: Literal["application/pdf"]
    pageNumber: Annotated[StrictInt, Field(ge=1, le=200)]
    byteLength: Annotated[StrictInt, Field(gt=0, le=MAX_FILE_BYTES)]
    sha256: Annotated[str, Field(pattern=r"^[0-9a-f]{64}$")]
    contentBase64: Annotated[str, Field(min_length=4, max_length=(MAX_FILE_BYTES * 4) // 3 + 8)]


def render(request: SurveyPageRequest) -> dict:
    try:
        content = base64.b64decode(request.contentBase64, validate=True)
    except (binascii.Error, ValueError):
        raise IntegrityRejected("CONTENT_ENCODING_INVALID") from None
    if len(content) != request.byteLength or hashlib.sha256(content).hexdigest() != request.sha256:
        raise IntegrityRejected("CONTENT_INTEGRITY_MISMATCH")
    try:
        reader = PdfReader(io.BytesIO(content))
        count = len(reader.pages)
    except Exception:
        raise IntegrityRejected("DOCUMENT_UNREADABLE") from None
    if request.pageNumber > count:
        raise IntegrityRejected("PAGE_NOT_FOUND")
    for side in SIDES:
        png = _draw(content, request.pageNumber, side)
        if len(png) <= MAX_PNG_BYTES:
            width, height = struct.unpack(">II", png[16:24])
            return {"schemaVersion": SCHEMA, "pageNumber": request.pageNumber, "pageCount": count,
                    "mediaType": "image/png", "width": width, "height": height,
                    "contentBase64": base64.b64encode(png).decode()}
    raise IntegrityRejected("PAGE_TOO_LARGE")


def _draw(content: bytes, page: int, side: int) -> bytes:
    with tempfile.TemporaryDirectory(prefix="bm-page-") as work:
        os.chmod(work, 0o700)
        source = os.path.join(work, "in.pdf")
        with open(source, "wb") as handle:
            handle.write(content)
        try:
            run = ocr.sandboxed_run(["pdftoppm", "-png", "-singlefile", "-f", str(page), "-l", str(page),
                                     "-scale-to", str(side), source, os.path.join(work, "page")], work, 20)
        except ocr.OcrUnavailable:
            raise IntegrityRejected("RENDERING_UNAVAILABLE") from None
        path = os.path.join(work, "page.png")
        if run.returncode != 0 or not os.path.exists(path):
            raise IntegrityRejected("DOCUMENT_UNREADABLE")
        with open(path, "rb") as handle:
            return handle.read()
