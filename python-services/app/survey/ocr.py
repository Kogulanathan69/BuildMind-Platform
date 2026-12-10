"""Local OCR for scanned survey documents (Tesseract CLI; PDFs rasterised with Poppler's pdftoppm).

Processing is entirely local: no external provider. Untrusted documents are handled in a sandbox:

* refuses to run as root;
* each tool runs as a separate process in its own session with a scrubbed environment, a private 0700 temporary
  working directory (always removed), and POSIX resource limits (address space, CPU seconds, output file size, open
  files, no core dumps);
* image dimensions and pixel counts are checked from the file header BEFORE any decoding (decompression-bomb guard);
* PDF rasterisation is capped in pages, output scale and total rendered bytes;
* optional network isolation: with ``BUILDMIND_OCR_NETWORK_ISOLATION=1`` each tool runs inside a new, empty network
  namespace (``unshare --net --map-root-user``); if that is unavailable OCR refuses to run (fail closed).

OCR text is evidence for human review only; callers must never treat OCR-derived values as verified.
"""
import os
import re
import shutil
import struct
import subprocess
import tempfile
import time
from dataclasses import dataclass

from app.survey import ocr_image
from app.survey.page_text import PageText

MAX_PAGES = 10
DPI = 200
MAX_RENDER_SIDE_PX = 3508  # A4 long side at 300 dpi
PAGE_TIMEOUT_SECONDS = 30
TOTAL_SECONDS = 45  # the whole document; below the caller's request timeout
MIN_WORD_CONFIDENCE = 20
MAX_IMAGE_SIDE_PX = 12000
MAX_IMAGE_PIXELS = 50_000_000
MAX_RENDERED_BYTES = 200 * 1024 * 1024
ADDRESS_SPACE_BYTES = 1536 * 1024 * 1024
OUTPUT_FILE_BYTES = 256 * 1024 * 1024
REQUESTED_LANGUAGES = ("eng", "sin", "tam")


class OcrUnavailable(RuntimeError):
    """Tesseract or pdftoppm is not installed, or the sandbox cannot be established."""


class OcrFailed(RuntimeError):
    """A fixed-message OCR failure (never contains document content)."""


def available() -> bool:
    return shutil.which("tesseract") is not None and shutil.which("pdftoppm") is not None


def _limits(cpu_seconds: int):
    def apply():  # runs in the child between fork and exec
        import resource
        resource.setrlimit(resource.RLIMIT_AS, (ADDRESS_SPACE_BYTES, ADDRESS_SPACE_BYTES))
        resource.setrlimit(resource.RLIMIT_CPU, (cpu_seconds, cpu_seconds))
        resource.setrlimit(resource.RLIMIT_FSIZE, (OUTPUT_FILE_BYTES, OUTPUT_FILE_BYTES))
        resource.setrlimit(resource.RLIMIT_NOFILE, (64, 64))
        resource.setrlimit(resource.RLIMIT_CORE, (0, 0))
    return apply


def _network_isolated() -> bool:
    return os.environ.get("BUILDMIND_OCR_NETWORK_ISOLATION") == "1"


def sandboxed_run(argv: list[str], cwd: str, timeout: int) -> subprocess.CompletedProcess:
    """Runs one tool under the sandbox. Raises OcrUnavailable when the sandbox cannot be established."""
    if hasattr(os, "geteuid") and os.geteuid() == 0:
        raise OcrUnavailable("OCR refuses to run as root.")
    if _network_isolated():
        if shutil.which("unshare") is None:
            raise OcrUnavailable("Network isolation requested but unavailable.")
        argv = ["unshare", "--net", "--map-root-user", "--", *argv]
    env = {"PATH": "/usr/bin:/bin", "OMP_THREAD_LIMIT": "1", "LC_ALL": "C.UTF-8", "HOME": cwd, "TMPDIR": cwd}
    if os.environ.get("TESSDATA_PREFIX"):
        env["TESSDATA_PREFIX"] = os.environ["TESSDATA_PREFIX"]
    result = subprocess.run(argv, capture_output=True, timeout=timeout, check=False, cwd=cwd, env=env,
                            start_new_session=True, preexec_fn=_limits(timeout + 5), stdin=subprocess.DEVNULL)
    if _network_isolated() and result.returncode != 0 and b"unshare" in result.stderr[:200]:
        raise OcrUnavailable("Network isolation could not be established.")
    return result


_languages_cache: str | None = None


def languages() -> str:
    """The requested OCR languages that are actually installed (English is required)."""
    global _languages_cache
    if _languages_cache is None:
        try:
            listed = subprocess.run(["tesseract", "--list-langs"], capture_output=True, timeout=15, check=False,
                                    env={"PATH": "/usr/bin:/bin"}, stdin=subprocess.DEVNULL)
            installed = set(listed.stdout.decode("utf-8", errors="replace").split())
        except (OSError, subprocess.TimeoutExpired):
            installed = set()
        chosen = [lang for lang in REQUESTED_LANGUAGES if lang in installed]
        if "eng" not in chosen:
            raise OcrUnavailable("English OCR data is not installed.")
        _languages_cache = "+".join(chosen)
    return _languages_cache


def _webp_dimensions(content: bytes) -> tuple[int, int]:
    if len(content) < 30 or content[:4] != b"RIFF" or content[8:12] != b"WEBP":
        raise OcrFailed("Image header is invalid.")
    chunk = content[12:16]
    if chunk == b"VP8X" and len(content) >= 30:
        w = 1 + int.from_bytes(content[24:27], "little")
        h = 1 + int.from_bytes(content[27:30], "little")
        return w, h
    if chunk == b"VP8 " and len(content) >= 30:
        if content[23:26] != b"\x9d\x01\x2a":
            raise OcrFailed("Image header is invalid.")
        w, h = struct.unpack("<HH", content[26:30])
        return w & 0x3FFF, h & 0x3FFF
    if chunk == b"VP8L" and len(content) >= 25:
        if content[20] != 0x2F:
            raise OcrFailed("Image header is invalid.")
        bits = int.from_bytes(content[21:25], "little")
        return (bits & 0x3FFF) + 1, ((bits >> 14) & 0x3FFF) + 1
    raise OcrFailed("Image header is invalid.")


def _tiff_dimensions(content: bytes) -> tuple[int, int]:
    if len(content) < 8:
        raise OcrFailed("Image header is invalid.")
    if content[:4] == b"II*\x00":
        endian = "<"
    elif content[:4] == b"MM\x00*":
        endian = ">"
    else:
        raise OcrFailed("Image header is invalid.")
    ifd_offset = struct.unpack(endian + "I", content[4:8])[0]
    if ifd_offset + 2 > len(content):
        raise OcrFailed("Image header is invalid.")
    count = struct.unpack(endian + "H", content[ifd_offset:ifd_offset + 2])[0]
    width = height = None
    for idx in range(min(count, 256)):
        entry = ifd_offset + 2 + idx * 12
        if entry + 12 > len(content):
            break
        tag, field_type, num_values = struct.unpack(endian + "HHI", content[entry:entry + 8])
        if tag in (256, 257) and num_values == 1:
            if field_type == 3:
                val = struct.unpack(endian + "H", content[entry + 8:entry + 10])[0]
            elif field_type == 4:
                val = struct.unpack(endian + "I", content[entry + 8:entry + 12])[0]
            else:
                continue
            if tag == 256:
                width = val
            else:
                height = val
            if width is not None and height is not None:
                return width, height
    raise OcrFailed("Image header is invalid.")


def image_dimensions(content: bytes, media_type: str) -> tuple[int, int]:
    """Width and height from image headers (PNG/JPEG/TIFF/WebP), without decoding pixel data."""
    if media_type == "image/png":
        if len(content) < 24 or content[:8] != b"\x89PNG\r\n\x1a\n" or content[12:16] != b"IHDR":
            raise OcrFailed("Image header is invalid.")
        return struct.unpack(">II", content[16:24])
    if media_type == "image/jpeg":
        if content[:2] != b"\xff\xd8":
            raise OcrFailed("Image header is invalid.")
        i = 2
        while i + 9 < len(content):
            if content[i] != 0xFF:
                raise OcrFailed("Image header is invalid.")
            marker = content[i + 1]
            if marker in (0xD8, 0x01) or 0xD0 <= marker <= 0xD7:
                i += 2
                continue
            length = struct.unpack(">H", content[i + 2:i + 4])[0]
            if 0xC0 <= marker <= 0xCF and marker not in (0xC4, 0xC8, 0xCC):
                height, width = struct.unpack(">HH", content[i + 5:i + 9])
                return width, height
            i += 2 + length
        raise OcrFailed("Image header is invalid.")
    if media_type == "image/tiff":
        return _tiff_dimensions(content)
    if media_type == "image/webp":
        return _webp_dimensions(content)
    raise OcrFailed("Unsupported media type for OCR.")


def check_image_limits(content: bytes, media_type: str) -> None:
    width, height = image_dimensions(content, media_type)
    if width == 0 or height == 0 or max(width, height) > MAX_IMAGE_SIDE_PX or width * height > MAX_IMAGE_PIXELS:
        raise OcrFailed("Image dimensions exceed the processing limits.")


@dataclass(frozen=True, slots=True)
class _Read:
    words: tuple  # (text, x0, y0, x1, y1, confidence, line key)
    mean: float
    doubtful: float  # share of words read with little confidence


class _Clock:
    """One time budget for the whole document, so a difficult scan cannot hold the worker."""

    def __init__(self, seconds: float):
        self.end = time.monotonic() + seconds

    def left(self) -> float:
        return self.end - time.monotonic()

    def timeout(self) -> int:
        return int(max(1, min(PAGE_TIMEOUT_SECONDS, self.left())))


def _tesseract(image_path: str, work: str, clock: _Clock, lang: str, psm: str = "3") -> _Read:
    try:
        result = sandboxed_run(["tesseract", image_path, "stdout", "-l", lang, "--psm", psm, "tsv"], work, clock.timeout())
    except subprocess.TimeoutExpired:
        raise OcrFailed("OCR timed out for a page.") from None
    if result.returncode != 0:
        raise OcrFailed("OCR could not read a page.")
    words = []
    for row in result.stdout.decode("utf-8", errors="replace").split("\n")[1:]:
        cells = row.rstrip("\r").split("\t")
        if len(cells) < 12 or cells[0] != "5" or not cells[11].strip():
            continue
        left, top, width, height, confidence = (float(c) for c in cells[6:11])
        if confidence < MIN_WORD_CONFIDENCE:
            continue
        words.append((cells[11].strip(), left, top, left + width, top + height, confidence, tuple(cells[2:5])))
    scores = [w[5] for w in words]
    mean = sum(scores) / len(scores) if scores else 0.0
    doubtful = sum(s < 60 for s in scores) / len(scores) if scores else 0.0
    return _Read(tuple(words), mean, doubtful)


def _poor(read: _Read) -> bool:
    return len(read.words) < 6 or read.mean < 65


def _sideways(read: _Read) -> bool:
    """Most words standing taller than they are wide: the page is turned, even if the letters were recognised."""
    long_words = [w for w in read.words if len(w[0]) >= 4]
    return len(long_words) >= 4 and sum(w[4] - w[2] > 1.3 * (w[3] - w[1]) for w in long_words) > len(long_words) / 2


def _orientation(image_path: str, work: str, clock: _Clock) -> int:
    """Degrees to turn the page clockwise so its text is upright, from Tesseract's orientation detection."""
    try:
        done = sandboxed_run(["tesseract", image_path, "stdout", "--psm", "0"], work, clock.timeout())
    except subprocess.TimeoutExpired:
        return 0
    report = done.stdout.decode("utf-8", errors="replace")
    turn = re.search(r"Rotate:\s*(90|180|270)", report)
    sure = re.search(r"Orientation confidence:\s*([\d.]+)", report)
    return int(turn.group(1)) if turn and sure and float(sure.group(1)) >= 1.0 else 0


_SINHALA_OR_TAMIL = re.compile("[\u0b80-\u0bff\u0d80-\u0dff]")
_TABLE_WORD = re.compile(r"^(?:lot|extent|metres|perches|lachchams|hectares)\b", re.IGNORECASE)


def _table_region(image, read: _Read, work: str, clock: _Clock, lang: str) -> _Read:
    """Reads the band below a table heading again, enlarged and without ruling lines."""
    anchors = [w for w in read.words if _TABLE_WORD.match(w[0])]
    rows = {}
    for word in anchors:
        rows.setdefault(round(word[2] / 20), []).append(word)
    header = max(rows.values(), key=len, default=[])
    if len(header) < 2 or clock.left() < 8:
        return read
    height = image.shape[0]
    top = int(max(0, min(w[2] for w in header) - 20))
    bottom = int(min(height, top + height * 0.22))
    band = ocr_image.without_rules(image[top:bottom])
    scale = 2
    target = os.path.join(work, "region.pgm")
    ocr_image.write_pgm(target, band.repeat(scale, axis=0).repeat(scale, axis=1))
    again = _tesseract(target, work, clock, lang, "6")
    inside = [w for w in read.words if top <= (w[2] + w[4]) / 2 < bottom]
    before = sum(w[5] for w in inside)
    if sum(w[5] for w in again.words) <= before * 1.05:
        return read
    moved = tuple((t, x0 / scale, y0 / scale + top, x1 / scale, y1 / scale + top, c, ("r", *key))
                  for t, x0, y0, x1, y1, c, key in again.words)
    outside = tuple(w for w in read.words if w not in inside)
    return _Read(outside + moved, read.mean, read.doubtful)


def _with_other_scripts(path: str, work: str, clock: _Clock, read: _Read) -> _Read:
    """Where English reading is doubtful, Tamil and Sinhala words are added from a second pass."""
    installed = languages()
    if installed == "eng" or (read.doubtful <= 0.2 and len(read.words) >= 6) or clock.left() < 8:
        return read
    other = _tesseract(path, work, clock, installed)
    if read.mean < 50 and other.mean > read.mean:
        return other
    extra = tuple(w for w in other.words if _SINHALA_OR_TAMIL.search(w[0]) and w[5] >= 50)
    if not extra:
        return read
    lines = {w[6] for w in extra}
    added = tuple((*w[:6], ("x", *w[6])) for w in other.words if w[6] in lines)
    covered = [w for w in read.words
               if not any(a[1] < (w[1] + w[3]) / 2 < a[3] and a[2] < (w[2] + w[4]) / 2 < a[4] for a in added)]
    return _Read(tuple(covered) + added, read.mean, read.doubtful)


def _page_text(number: int, read: _Read, size: tuple, turn: int) -> PageText:
    lines: dict = {}
    for word in read.words:
        lines.setdefault(word[6], []).append(word)
    ordered = sorted(lines.values(), key=lambda ws: (min(w[2] for w in ws), min(w[1] for w in ws)))
    text = "\n".join(" ".join(w[0] for w in sorted(ws, key=lambda w: w[1])) for ws in ordered)
    return PageText(page_number=number, text=text, words=tuple(w[:6] for w in read.words), size=size, turn=turn)


def _read_raster(number: int, path: str, work: str, clock: _Clock) -> PageText:
    """One greyscale page: contrast and skew correction, then (only if it reads poorly) orientation, then regions."""
    image = ocr_image.stretch_contrast(ocr_image.read_pgm(path))
    angle = ocr_image.skew_angle(image)
    if angle:  # a tilted scan reads word by word but puts table figures on the wrong rows
        image = ocr_image.rotate_small(image, angle)
    prepared = os.path.join(work, "prepared.pgm")
    ocr_image.write_pgm(prepared, image)
    read, turn = _tesseract(prepared, work, clock, "eng"), 0
    sideways = _sideways(read)
    if (sideways or _poor(read)) and clock.left() > 8:
        wanted = _orientation(prepared, work, clock)
        turned = ocr_image.turn_clockwise(image, wanted)
        again_angle = ocr_image.skew_angle(turned) if wanted else 0.0
        if again_angle:
            turned = ocr_image.rotate_small(turned, again_angle)
        if wanted:
            ocr_image.write_pgm(prepared, turned)
            again = _tesseract(prepared, work, clock, "eng")
            if (sideways and not _sideways(again)) or sum(w[5] for w in again.words) > sum(w[5] for w in read.words):
                read, image, turn = again, turned, wanted
            else:
                ocr_image.write_pgm(prepared, image)
    read = _with_other_scripts(prepared, work, clock, read)
    read = _table_region(image, read, work, clock, "eng")
    return _page_text(number, read, (image.shape[1], image.shape[0]), turn)


def _rasterise(pdf: bytes, work: str, clock: _Clock, first: int, last: int) -> list[tuple[int, str]]:
    source = os.path.join(work, "document.pdf")
    with open(source, "wb") as handle:
        handle.write(pdf)
    try:
        rendered = sandboxed_run(
            ["pdftoppm", "-r", str(DPI), "-scale-to", str(MAX_RENDER_SIDE_PX), "-f", str(first), "-l", str(last), "-gray",
             source, os.path.join(work, "page")], work, clock.timeout())
    except subprocess.TimeoutExpired:
        raise OcrFailed("PDF rasterisation timed out.") from None
    if rendered.returncode != 0:
        raise OcrFailed("PDF could not be rasterised.")
    images = sorted((int(m.group(1)), os.path.join(work, name)) for name in os.listdir(work)
                    if (m := re.fullmatch(r"page-0*(\d+)\.pgm", name)))[:MAX_PAGES]
    if sum(os.path.getsize(path) for _, path in images) > MAX_RENDERED_BYTES:
        raise OcrFailed("Rendered PDF exceeds the processing limits.")
    return images


def ocr_pages(content: bytes, media_type: str, pages: list[int] | None = None) -> tuple[PageText, ...]:
    """Reads a scanned PDF (all pages, or only those asked for) or an image. Pages not reached within the time
    budget are left out of the result."""
    if not available():
        raise OcrUnavailable("Local OCR is not installed.")
    clock = _Clock(TOTAL_SECONDS)
    with tempfile.TemporaryDirectory(prefix="bm-ocr-") as work:
        os.chmod(work, 0o700)
        image_extensions = {
            "image/png": "page.png",
            "image/jpeg": "page.jpg",
            "image/tiff": "page.tif",
            "image/webp": "page.webp",
        }
        if media_type in image_extensions:
            check_image_limits(content, media_type)
            wrapped = ocr_image.image_as_pdf(content, media_type)
            if wrapped is not None:
                try:
                    width, height = image_dimensions(content, media_type)
                    # One PDF point per source pixel, rendered at its own size (bounded).
                    source = os.path.join(work, "wrapped.pdf")
                    with open(source, "wb") as handle:
                        handle.write(wrapped)
                    side = min(MAX_RENDER_SIDE_PX, max(width, height, 1600))
                    done = sandboxed_run(["pdftoppm", "-scale-to", str(side), "-gray", "-singlefile", source,
                                          os.path.join(work, "image")], work, clock.timeout())
                    if done.returncode == 0:
                        return (_read_raster(1, os.path.join(work, "image.pgm"), work, clock),)
                except (subprocess.TimeoutExpired, ValueError, OSError):
                    pass  # read the original file instead
            source = os.path.join(work, image_extensions[media_type])
            with open(source, "wb") as handle:
                handle.write(content)
            width, height = image_dimensions(content, media_type)
            read = _with_other_scripts(source, work, clock, _tesseract(source, work, clock, "eng"))
            return (_page_text(1, read, (width, height), 0),)
        if media_type != "application/pdf":
            raise OcrFailed("Unsupported media type for OCR.")
        wanted = sorted(set(pages or ()))[:MAX_PAGES]
        images = _rasterise(content, work, clock, wanted[0] if wanted else 1, wanted[-1] if wanted else MAX_PAGES)
        result = []
        for number, path in images:
            if wanted and number not in wanted:
                continue
            if result and clock.left() < 8:
                break
            result.append(_read_raster(number, path, work, clock))
        return tuple(result)
