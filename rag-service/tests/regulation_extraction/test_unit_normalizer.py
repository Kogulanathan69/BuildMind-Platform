import pytest

from regulation_extraction.unit_normalizer import normalize_measurement, parse_number_token


def test_unit_normalizer_converts_feet_mm_cm_sqft_and_perches():
    assert normalize_measurement(10, "feet") == (3.048, "m")
    assert normalize_measurement(3000, "mm") == (3.0, "m")
    assert normalize_measurement(150, "cm") == (1.5, "m")
    assert normalize_measurement(65, "percent") == (65.0, "percent")
    val_m2, unit_m2 = normalize_measurement(10, "perches")
    assert unit_m2 == "m2"
    assert val_m2 == pytest.approx(252.928526, rel=1e-5)


def test_parse_number_token_handles_words_and_rejects_bad_units():
    assert parse_number_token("three") == 3.0
    assert parse_number_token("sixty five") == 65.0
    assert parse_number_token("12.5") == 12.5
    with pytest.raises(ValueError):
        normalize_measurement(-1.0, "m")
    with pytest.raises(ValueError):
        normalize_measurement(5.0, "cubits")
