"""One to three validated alternatives: nothing is padded, and zero is the only count that fails."""
import pytest

from app.internal import generation_v3
from tests.v3.test_generation_v3 import run

# The eight-room programme on a plot with three road sides: only two of the strategies fit.
EIGHT_ROOMS = [("bedroom", 3, 3), ("bedroom", 3, 3), ("livingRoom", 4, 3), ("kitchen", 2.5, 2.5),
               ("bathroom", 2, 2), ("bathroom", 2, 2), ("diningRoom", 3, 2.8), ("study", 2.4, 2.4)]
PLOT = [(0, 0), (17.1, 0), (17.1, 14.7), (0, 14.7)]


@pytest.mark.parametrize("count", [1, 2, 3])
def test_every_valid_count_up_to_three_succeeds_unpadded(monkeypatch, count):
    real = generation_v3.select_v3
    monkeypatch.setattr(generation_v3, "select_v3", lambda accepted, preferred: real(accepted, preferred)[:count])
    result = run()
    assert result["outcome"] == "SUCCESS" and result["reasonCode"] is None
    assert len(result["alternatives"]) == count
    assert len({a["diversitySignature"]["value"] for a in result["alternatives"]}) == count
    assert result["v3"]["status"] == "SUCCESS"


def test_no_valid_candidate_is_the_only_failure(monkeypatch):
    monkeypatch.setattr(generation_v3, "select_v3", lambda accepted, preferred: [])
    result = run()
    assert result["outcome"] != "SUCCESS" and result["alternatives"] == []


def test_two_feasible_layouts_on_a_constrained_plot_are_both_returned():
    result = run(parcel=PLOT, roles=("FRONT", "FRONT", "SIDE", "FRONT"), programme=EIGHT_ROOMS)
    assert result["outcome"] == "SUCCESS", result["reasonCode"]
    assert len(result["alternatives"]) == 2
