"""Real local OCR on SYNTHETIC scans of the made-up survey: image-only PDF, image upload, turned, skewed, faded."""
import base64
import hashlib
import os
import struct
import subprocess
import tempfile
import zlib

import numpy as np
import pytest

from app.internal.survey_extract import SurveyExtractRequest, extract
from app.survey import ocr_image
from tests.survey_fixtures import local_survey


def _scan(dpi: int = 200) -> np.ndarray:
    with tempfile.TemporaryDirectory() as work:
        source = os.path.join(work, "s.pdf")
        open(source, "wb").write(local_survey().build())
        subprocess.run(["pdftoppm", "-r", str(dpi), "-gray", "-singlefile", source, os.path.join(work, "s")], check=True)
        return ocr_image.read_pgm(os.path.join(work, "s.pgm"))


def _png(image: np.ndarray) -> bytes:
    def chunk(kind: bytes, data: bytes) -> bytes:
        return struct.pack(">I", len(data)) + kind + data + struct.pack(">I", zlib.crc32(kind + data))

    rows = b"".join(b"\x00" + row.tobytes() for row in image)
    header = struct.pack(">IIBBBBB", image.shape[1], image.shape[0], 8, 0, 0, 0, 0)
    return b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", header) + chunk(b"IDAT", zlib.compress(rows)) + chunk(b"IEND", b"")


def _scanned_pdf(image: np.ndarray) -> bytes:
    return ocr_image.image_as_pdf(_png(image), "image/png")


def _read(content: bytes, media: str) -> dict:
    request = SurveyExtractRequest.model_validate({
        "schemaVersion": "captain-survey-extract/1", "extractionId": "00000000-0000-4000-8000-0000000000e3",
        "fileId": "00000000-0000-4000-8000-0000000000f3", "mediaType": media, "byteLength": len(content),
        "sha256": hashlib.sha256(content).hexdigest(), "contentBase64": base64.b64encode(content).decode()})
    return extract(request)


def _check(result: dict) -> None:
    extraction = result["extraction"]
    values = {f["key"]: f for f in extraction["fields"]}
    seen = {k: v["value"] for k, v in values.items()}
    assert result["method"] == "OCR" and extraction["status"] == "NEEDS_REVIEW", seen
    assert extraction["lot_reference"]["value"] == "7", seen
    assert extraction["reported_area"]["value"] == 455.20, seen
    assert extraction["reported_area"]["review_status"] == "REVIEW_REQUIRED"
    assert values["area_m2"]["method"] == "OCR" and values["area_m2"]["classification"] == "NEEDS_REVIEW"
    # OCR may split a word; the reading is kept as seen, and the recognised district comes from `canonical`.
    district = values["district"]
    assert district["canonical"] == "jaffna" or (district["classification"] == "NEEDS_REVIEW"
                                                 and any("recognised" in w for w in district["warnings"])), seen
    region = values["area_m2"]["region"]
    assert region and all(0 <= v <= 1 for v in region)


def test_scanned_pdf():
    _check(_read(_scanned_pdf(_scan()), "application/pdf"))


def test_png_upload():
    _check(_read(_png(_scan()), "image/png"))


@pytest.mark.parametrize("turn", [90, 180, 270])
def test_turned_scan_is_read_upright_and_regions_refer_to_the_page_as_shown(turn):
    upright = _read(_scanned_pdf(_scan()), "application/pdf")
    turned_image = ocr_image.turn_clockwise(_scan(), (360 - turn) % 360)
    result = _read(_scanned_pdf(turned_image), "application/pdf")
    _check(result)
    area = lambda r: next(f for f in r["extraction"]["fields"] if f["key"] == "area_m2")["region"]
    x0, y0, x1, y1 = area(upright)
    cx, cy = (x0 + x1) / 2, (y0 + y1) / 2
    expected = {90: (cy, 1 - cx), 180: (1 - cx, 1 - cy), 270: (1 - cy, cx)}[turn]
    a, b, c, d = area(result)
    assert (a + c) / 2 == pytest.approx(expected[0], abs=0.03) and (b + d) / 2 == pytest.approx(expected[1], abs=0.03)


def test_skewed_scan():
    _check(_read(_scanned_pdf(ocr_image.rotate_small(_scan(), 3.0)), "application/pdf"))


def test_faded_noisy_scan():
    image = _scan().astype(np.float32)
    faded = 150 + image * (80 / 255) + np.random.default_rng(7).normal(0, 4, image.shape)
    _check(_read(_scanned_pdf(np.clip(faded, 0, 255).astype(np.uint8)), "application/pdf"))
