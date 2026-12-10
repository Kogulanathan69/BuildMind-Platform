"""Page image preparation for OCR, with numpy only: greyscale PGM in, greyscale PGM out."""
import struct

import numpy as np


def read_pgm(path: str) -> np.ndarray:
    with open(path, "rb") as handle:
        data = handle.read()
    fields, offset = [], 0
    while len(fields) < 4:
        while data[offset:offset + 1].isspace():
            offset += 1
        if data[offset:offset + 1] == b"#":
            offset = data.index(b"\n", offset) + 1
            continue
        end = offset
        while not data[end:end + 1].isspace():
            end += 1
        fields.append(data[offset:end])
        offset = end
    if fields[0] != b"P5" or int(fields[3]) > 255:
        raise ValueError("unsupported raster")
    width, height = int(fields[1]), int(fields[2])
    return np.frombuffer(data, dtype=np.uint8, count=width * height, offset=offset + 1).reshape(height, width)


def write_pgm(path: str, image: np.ndarray) -> None:
    with open(path, "wb") as handle:
        handle.write(b"P5\n%d %d\n255\n" % (image.shape[1], image.shape[0]))
        handle.write(image.astype(np.uint8).tobytes())


def stretch_contrast(image: np.ndarray) -> np.ndarray:
    """Spreads a faded scan over the full grey range; images that already use it are returned unchanged."""
    low, high = np.percentile(image, (0.5, 99.5))
    if high - low >= 200 or high - low < 8:
        return image
    return np.clip((image.astype(np.float32) - low) * (255.0 / (high - low)), 0, 255).astype(np.uint8)


def turn_clockwise(image: np.ndarray, degrees: int) -> np.ndarray:
    return np.rot90(image, k=-(degrees // 90) % 4).copy() if degrees % 360 else image


def skew_angle(image: np.ndarray, limit: float = 6.0, step: float = 0.25) -> float:
    """The small rotation (degrees) that best lines the dark pixels up into text rows."""
    ys, xs = np.nonzero(image < 128)
    if ys.size < 200:
        return 0.0
    if ys.size > 40_000:
        keep = np.linspace(0, ys.size - 1, 40_000).astype(int)
        ys, xs = ys[keep], xs[keep]

    def score(angle: float) -> float:
        projected = ys - xs * np.tan(np.radians(angle))
        counts = np.bincount((projected - projected.min()).astype(int) // 2)
        return float(np.sum(counts.astype(np.float64) ** 2))

    angles = np.arange(-limit, limit + step / 2, step)
    scores = [score(a) for a in angles]
    best = int(np.argmax(scores))
    return float(angles[best]) if scores[best] > 1.08 * score(0.0) else 0.0


def rotate_small(image: np.ndarray, angle: float) -> np.ndarray:
    """Rotates about the centre (nearest pixel) to remove a skew measured by ``skew_angle``; background white."""
    height, width = image.shape
    radians = np.radians(angle)
    cos, sin = np.cos(radians), np.sin(radians)
    ys, xs = np.mgrid[0:height, 0:width].astype(np.float32)
    dx, dy = xs - width / 2, ys - height / 2
    source_x = np.rint(cos * dx - sin * dy + width / 2).astype(np.int32)
    source_y = np.rint(sin * dx + cos * dy + height / 2).astype(np.int32)
    inside = (source_x >= 0) & (source_x < width) & (source_y >= 0) & (source_y < height)
    result = np.full_like(image, 255)
    result[inside] = image[source_y[inside], source_x[inside]]
    return result


def _long_runs(mask: np.ndarray, length: int) -> np.ndarray:
    """Pixels belonging to a horizontal run of at least ``length`` set pixels."""
    if mask.shape[1] <= length:
        return np.zeros_like(mask)
    total = np.zeros((mask.shape[0], mask.shape[1] + 1), dtype=np.int32)
    np.cumsum(mask, axis=1, out=total[:, 1:])
    starts = (total[:, length:] - total[:, :-length]) == length
    marks = np.zeros((mask.shape[0], mask.shape[1] + 1), dtype=np.int32)
    marks[:, :starts.shape[1]] += starts
    marks[:, length:length + starts.shape[1]] -= starts
    return np.cumsum(marks[:, :-1], axis=1) > 0


def without_rules(image: np.ndarray) -> np.ndarray:
    """Removes long table rules, which otherwise merge with the figures beside them."""
    dark = image < 160
    horizontal = _long_runs(dark, max(60, image.shape[1] // 12))
    vertical = _long_runs(dark.T, max(60, image.shape[1] // 14)).T
    result = image.copy()
    result[horizontal | vertical] = 255
    return result


def image_as_pdf(content: bytes, media_type: str) -> bytes | None:
    """Wraps a JPEG, or a plain greyscale/RGB PNG, in a one-page PDF so Poppler can decode it to pixels.
    Returns None for other encodings, which Tesseract then reads directly."""
    if media_type == "image/jpeg":
        i = 2
        while i + 9 < len(content):
            marker = content[i + 1]
            if content[i] != 0xFF:
                return None
            if marker in (0xD8, 0x01) or 0xD0 <= marker <= 0xD7:
                i += 2
                continue
            if 0xC0 <= marker <= 0xCF and marker not in (0xC4, 0xC8, 0xCC):
                height, width = struct.unpack(">HH", content[i + 5:i + 9])
                components = content[i + 9]
                if components not in (1, 3):
                    return None
                space = b"/DeviceGray" if components == 1 else b"/DeviceRGB"
                return _image_pdf(width, height, space, 8, b"/Filter /DCTDecode", content)
            i += 2 + struct.unpack(">H", content[i + 2:i + 4])[0]
        return None
    if media_type == "image/png" and len(content) > 33:
        width, height, depth, colour, _, _, interlace = struct.unpack(">IIBBBBB", content[16:29])
        if colour not in (0, 2) or depth != 8 or interlace:
            return None
        data, i = bytearray(), 8
        while i + 12 <= len(content):
            length = struct.unpack(">I", content[i:i + 4])[0]
            if content[i + 4:i + 8] == b"IDAT":
                data += content[i + 8:i + 8 + length]
            i += 12 + length
        colours = 1 if colour == 0 else 3
        space = b"/DeviceGray" if colour == 0 else b"/DeviceRGB"
        parms = b"/Filter /FlateDecode /DecodeParms << /Predictor 15 /Colors %d /BitsPerComponent 8 /Columns %d >>" % (colours, width)
        return _image_pdf(width, height, space, depth, parms, bytes(data))
    return None


def _image_pdf(width: int, height: int, space: bytes, depth: int, filters: bytes, data: bytes) -> bytes:
    content = b"q %d 0 0 %d 0 0 cm /I Do Q" % (width, height)
    objects = [
        b"<< /Type /Catalog /Pages 2 0 R >>",
        b"<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
        b"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 %d %d] /Resources << /XObject << /I 4 0 R >> >> /Contents 5 0 R >>"
        % (width, height),
        b"<< /Type /XObject /Subtype /Image /Width %d /Height %d /ColorSpace %s /BitsPerComponent %d %s /Length %d >>\n"
        b"stream\n" % (width, height, space, depth, filters, len(data)) + data + b"\nendstream",
        b"<< /Length %d >>\nstream\n" % len(content) + content + b"\nendstream",
    ]
    pdf, offsets = bytearray(b"%PDF-1.5\n"), []
    for number, body in enumerate(objects, start=1):
        offsets.append(len(pdf))
        pdf += b"%d 0 obj\n" % number + body + b"\nendobj\n"
    xref = len(pdf)
    pdf += b"xref\n0 %d\n0000000000 65535 f \n" % (len(objects) + 1)
    for offset in offsets:
        pdf += b"%010d 00000 n \n" % offset
    pdf += b"trailer\n<< /Size %d /Root 1 0 R >>\nstartxref\n%d\n%%%%EOF" % (len(objects) + 1, xref)
    return bytes(pdf)
