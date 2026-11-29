from regulation_extraction.condition_parser import parse_conditions


def test_condition_parser_extracts_numeric_zone_use_and_flags_complex():
    text = (
        "For residential buildings in a low density zone where road width is at least 6 m "
        "and plot area is less than 250 m2 and where corner splay applies, minimum front setback shall be 3 m."
    )
    conditions, unresolved = parse_conditions(text)
    fields = {(c.field, c.comparator, c.value, c.unit) for c in conditions}
    assert ("road_width_m", ">=", 6.0, "m") in fields
    assert ("plot_area_m2", "<", 250.0, "m2") in fields
    assert ("zone", "==", "low density", None) in fields
    assert ("building_use", "==", "residential", None) in fields
    assert len(unresolved) == 1
    assert "corner splay" in unresolved[0].lower()
