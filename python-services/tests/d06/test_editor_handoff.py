"""
D06-C: M3 Editor Handoff tests — ISOLATED
Covers: valid handoff preparation, geometry hash mismatch, candidate mismatch,
        missing M3 interface blocker.
"""
from __future__ import annotations

import pytest

from app.plans.d06.editor_handoff import (
    HandoffGeometryMismatchError,
    HandoffMissingInterfaceError,
    deliver_to_m3,
    prepare_m3_handoff,
)
from app.plans.d06.contracts import (
    CandidateGeometry,
    M3HandoffPackage,
    SelectedAlternativeRef,
)
from app.plans.d06.selection import select_alternative
from tests.d06.helpers import (
    make_land_rev,
    make_project_ref,
    make_req_rev,
    make_selection_request,
    make_valid_geometry,
)


VALID_JOB_CANDS = frozenset(["cand-1"])


def _make_selected_ref(geom: CandidateGeometry) -> SelectedAlternativeRef:
    req = make_selection_request(geom)
    return select_alternative(
        request=req,
        geometry=geom,
        job_candidate_ids=VALID_JOB_CANDS,
        current_land_revision=make_land_rev(),
        current_requirements_revision=make_req_rev(),
    )


class TestPrepareHandoff:
    def test_valid_handoff_returns_package(self):
        geom = make_valid_geometry("cand-1")
        ref = _make_selected_ref(geom)
        pkg = prepare_m3_handoff(ref, geom)
        assert isinstance(pkg, M3HandoffPackage)
        assert pkg.selected_ref is ref
        assert pkg.geometry is geom

    def test_package_preserves_all_identity_bindings(self):
        geom = make_valid_geometry("cand-1")
        ref = _make_selected_ref(geom)
        pkg = prepare_m3_handoff(ref, geom)
        assert pkg.selected_ref.geometry_hash == geom.geometry_hash
        assert pkg.selected_ref.candidate_id == geom.candidate_id
        assert pkg.selected_ref.land_revision_id == "land-rev-1"
        assert pkg.selected_ref.requirements_revision_id == "req-rev-1"

    def test_exact_geometry_hash_in_handoff(self):
        geom = make_valid_geometry("cand-1")
        ref = _make_selected_ref(geom)
        pkg = prepare_m3_handoff(ref, geom)
        assert pkg.geometry.geometry_hash == ref.geometry_hash


class TestHandoffGeometryMismatch:
    def test_hash_mismatch_raises(self):
        geom = make_valid_geometry("cand-1")
        ref = _make_selected_ref(geom)
        # Create geometry with a different candidate id to force mismatch
        other_geom = make_valid_geometry("cand-2")
        with pytest.raises(HandoffGeometryMismatchError):
            prepare_m3_handoff(ref, other_geom)

    def test_candidate_id_mismatch_raises(self):
        geom1 = make_valid_geometry("cand-1")
        geom2 = make_valid_geometry("cand-2")
        ref1 = _make_selected_ref(geom1)
        with pytest.raises(HandoffGeometryMismatchError, match="candidate_id"):
            prepare_m3_handoff(ref1, geom2)


class TestDeliverToM3:
    def test_deliver_raises_blocker_error(self):
        """
        Verifies that deliver_to_m3 raises HandoffMissingInterfaceError
        until M3 provides the interface.  This is the documented integration
        blocker — the test asserts the blocker is correctly signalled.
        """
        geom = make_valid_geometry("cand-1")
        ref = _make_selected_ref(geom)
        pkg = prepare_m3_handoff(ref, geom)
        with pytest.raises(HandoffMissingInterfaceError, match="M3"):
            deliver_to_m3(pkg)
