from regulation_extraction.exception_parser import parse_exceptions


def test_exception_parser_preserves_unless_and_provided_that_qualifiers():
    text = (
        "Minimum rear setback shall be 3 m, unless the plot abuts a public lane at rear, "
        "provided that light and ventilation openings are maintained."
    )
    exceptions = parse_exceptions(text, clause="Regulation 14")
    assert len(exceptions) == 2
    triggers = {e.trigger for e in exceptions}
    assert triggers == {"unless", "provided that"}
    assert all(e.clause == "Regulation 14" for e in exceptions)
