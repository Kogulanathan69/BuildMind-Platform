from hashlib import sha256

import pytest

from app.geometry.land_integrity import verify_land_geometry_bytes


PAYLOAD = b'{"type":"Polygon","coordinates":[]}'
HASH = "sha256:" + sha256(PAYLOAD).hexdigest()


def verify(payload=PAYLOAD, expected_hash=HASH, limit=1024):
    return verify_land_geometry_bytes(
        payload,
        expected_hash,
        max_payload_bytes=limit,
    )


def test_exact_bytes_are_verified():
    result = verify()
    assert result.verified is True
    assert result.code == "LAND_GEOMETRY_BYTES_VERIFIED"


@pytest.mark.parametrize(
    "payload",
    [
        PAYLOAD + b" ",
        PAYLOAD + b"\\n",
        b'{"coordinates":[],"type":"Polygon"}',
        b'{"type": "Polygon","coordinates":[]}',
    ],
)
def test_no_json_normalization_or_reordering(payload):
    result = verify(payload)
    assert result.verified is False
    assert result.code == "LAND_GEOMETRY_HASH_MISMATCH"


@pytest.mark.parametrize(
    "expected_hash",
    [
        None,
        "",
        "b" * 64,
        "sha256:" + "A" * 64,
        "sha256:" + "g" * 64,
        "sha256:" + "b" * 63,
        HASH + "\\n",
    ],
)
def test_malformed_hash_is_rejected(expected_hash):
    assert verify(expected_hash=expected_hash).code == (
        "LAND_GEOMETRY_HASH_INVALID"
    )


@pytest.mark.parametrize(
    "payload",
    [None, b"", "geometry", bytearray(PAYLOAD)],
)
def test_payload_must_be_nonempty_immutable_bytes(payload):
    assert verify(payload=payload).code == (
        "LAND_GEOMETRY_BYTES_REQUIRED"
    )


@pytest.mark.parametrize("limit", [0, -1, True, None, 1.5])
def test_invalid_size_policy_is_rejected(limit):
    assert verify(limit=limit).code == "INVALID_SIZE_POLICY"


def test_exact_payload_limit_is_accepted():
    assert verify(limit=len(PAYLOAD)).verified


def test_payload_over_limit_is_rejected():
    assert verify(limit=len(PAYLOAD) - 1).code == (
        "LAND_GEOMETRY_TOO_LARGE"
    )


def test_invalid_utf8_is_rejected_even_with_matching_hash():
    payload = bytes([255, 254])
    expected = "sha256:" + sha256(payload).hexdigest()
    result = verify(payload, expected)
    assert not result.verified
    assert result.code == "LAND_GEOMETRY_UTF8_INVALID"


def test_unicode_exact_utf8_bytes():
    payload = '{"name":"\\u0ba8\\u0bbf\\u0bb2\\u0bae\\u0bcd"}'.encode("utf-8")
    expected = "sha256:" + sha256(payload).hexdigest()
    assert verify(payload, expected).verified


def test_hash_verification_does_not_claim_geometry_validity():
    payload = b"not a geometry document"
    expected = "sha256:" + sha256(payload).hexdigest()
    result = verify(payload, expected)
    assert result.verified
    assert result.code == "LAND_GEOMETRY_BYTES_VERIFIED"
    assert not hasattr(result, "geometry_valid")
    assert not hasattr(result, "authoritative")
