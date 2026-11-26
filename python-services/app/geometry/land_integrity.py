"""Isolated exact-byte land geometry integrity verification.

The expected hash must come from an independently trusted land
revision provider. This module verifies byte integrity only.
It does not establish confirmation, ownership, revision authority,
coordinate-frame identity or geometric validity.
"""

from dataclasses import dataclass
from hashlib import sha256
from hmac import compare_digest
import re


_HASH_PATTERN = re.compile(r"sha256:[0-9a-f]{64}")


@dataclass(frozen=True)
class LandIntegrityResult:
    verified: bool
    code: str


def verify_land_geometry_bytes(
    payload: bytes,
    expected_hash: str,
    *,
    max_payload_bytes: int,
) -> LandIntegrityResult:
    """Verify exact UTF-8 bytes without normalizing JSON."""

    if (
        isinstance(max_payload_bytes, bool)
        or not isinstance(max_payload_bytes, int)
        or max_payload_bytes <= 0
    ):
        return LandIntegrityResult(False, "INVALID_SIZE_POLICY")

    if not isinstance(payload, bytes) or not payload:
        return LandIntegrityResult(False, "LAND_GEOMETRY_BYTES_REQUIRED")

    if len(payload) > max_payload_bytes:
        return LandIntegrityResult(False, "LAND_GEOMETRY_TOO_LARGE")

    if (
        not isinstance(expected_hash, str)
        or _HASH_PATTERN.fullmatch(expected_hash) is None
    ):
        return LandIntegrityResult(False, "LAND_GEOMETRY_HASH_INVALID")

    try:
        payload.decode("utf-8", errors="strict")
    except UnicodeDecodeError:
        return LandIntegrityResult(False, "LAND_GEOMETRY_UTF8_INVALID")

    actual_hash = "sha256:" + sha256(payload).hexdigest()

    if not compare_digest(actual_hash, expected_hash):
        return LandIntegrityResult(False, "LAND_GEOMETRY_HASH_MISMATCH")

    return LandIntegrityResult(True, "LAND_GEOMETRY_BYTES_VERIFIED")
