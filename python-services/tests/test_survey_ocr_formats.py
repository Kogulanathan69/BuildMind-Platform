import hashlib
import struct
from uuid import uuid4

import pytest

from app.internal.survey_extract import SurveyExtractRequest
from app.survey import ocr


def _tiff_bytes(endian: str, width: int, height: int) -> bytes:
    header = (b"II*\x00" if endian == "<" else b"MM\x00*") + struct.pack(endian + "I", 8)
    count = struct.pack(endian + "H", 2)
    e1 = struct.pack(endian + "HHII", 256, 4, 1, width)
    e2 = struct.pack(endian + "HHII", 257, 4, 1, height)
    return header + count + e1 + e2 + b"\x00\x00\x00\x00"


def _webp_vp8x(width: int, height: int) -> bytes:
    w_bytes = (width - 1).to_bytes(3, "little")
    h_bytes = (height - 1).to_bytes(3, "little")
    return b"RIFF" + struct.pack("<I", 22) + b"WEBP" + b"VP8X" + struct.pack("<I", 10) + b"\x00\x00\x00\x00" + w_bytes + h_bytes


def test_tiff_and_webp_dimensions_and_limits() -> None:
    assert ocr.image_dimensions(_tiff_bytes("<", 1600, 1200), "image/tiff") == (1600, 1200)
    assert ocr.image_dimensions(_tiff_bytes(">", 2400, 1800), "image/tiff") == (2400, 1800)
    assert ocr.image_dimensions(_webp_vp8x(1920, 1080), "image/webp") == (1920, 1080)

    with pytest.raises(ocr.OcrFailed):
        ocr.check_image_limits(_tiff_bytes("<", 20000, 5000), "image/tiff")
    with pytest.raises(ocr.OcrFailed):
        ocr.check_image_limits(_webp_vp8x(15000, 1000), "image/webp")


def test_survey_extract_request_accepts_tiff_and_webp() -> None:
    for media_type in ("image/tiff", "image/webp"):
        req = SurveyExtractRequest(
            schemaVersion="captain-survey-extract/1",
            extractionId=uuid4(),
            fileId=uuid4(),
            mediaType=media_type,
            byteLength=8,
            sha256=hashlib.sha256(b"12345678").hexdigest(),
            contentBase64="MTIzNDU2Nzg=",
        )
        assert req.mediaType == media_type
