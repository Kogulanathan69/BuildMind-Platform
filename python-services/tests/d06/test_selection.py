"""
D06-B: Alternative Selection tests — ISOLATED
Covers: valid selection, unauthorized actor, wrong project/job, stale revisions,
        geometry hash mismatch, untrusted evidence, alternative not in job,
        invalid job state, pending state, empty candidate ID, None evidence,
        client bypass attempt, owner ID sourced from server context.
"""
from __future__ import annotations

import pytest

from app.plans.d06.selection import (
    AlternativeNotInJobError,
    GeometryMismatchError,
    InvalidJobStateError,
    SelectionError,
    StaleRevisionError,
    UnauthorizedSelectionError,
    UntrustedEvidenceError,
    select_alternative,
)
from app.plans.d06.contracts import (
    ActorContext,
    CandidateGeometry,
    RevisionRef,
    SelectedAlternativeRef,
    ValidationEvidence,
)
from tests.d06.helpers import (
    make_job_ref,
    make_land_rev,
    make_project_ref,
    make_req_rev,
    make_selection_request,
    make_trusted_evidence,
    make_valid_geometry,
    make_verified_actor,
    _SENTINEL_HASH,
)


VALID_JOB_CANDS = frozenset(["cand-1"])


def _do_select(request, geometry, land_rev=None, req_rev=None, job_cands=None):
    return select_alternative(
        request=request,
        geometry=geometry,
        job_candidate_ids=job_cands or VALID_JOB_CANDS,
        current_land_revision=land_rev or make_land_rev(),
        current_requirements_revision=req_rev or make_req_rev(),
    )


class TestValidSelection:
    def test_happy_path_returns_selected_ref(self):
        geom = make_valid_geometry("cand-1")
        req = make_selection_request(geom)
        ref = _do_select(req, geom)
        assert isinstance(ref, SelectedAlternativeRef)
        assert ref.candidate_id == "cand-1"
        assert ref.owner_id == "owner-123"
        assert ref.geometry_hash == geom.geometry_hash
        assert ref.land_revision_id == "land-rev-1"
        assert ref.requirements_revision_id == "req-rev-1"
        assert ref.evidence_id == "ev-1"

    def test_selection_id_is_unique_each_call(self):
        geom = make_valid_geometry("cand-1")
        req = make_selection_request(geom)
        ref1 = _do_select(req, geom)
        ref2 = _do_select(req, geom)
        assert ref1.selection_id != ref2.selection_id

    def test_all_identity_fields_preserved(self):
        geom = make_valid_geometry("cand-1")
        req = make_selection_request(geom)
        ref = _do_select(req, geom)
        assert ref.job_id == "job-1"
        assert ref.project_id == "proj-1"
        assert ref.geometry_hash == geom.geometry_hash


class TestUnauthorizedActor:
    def test_unverified_actor_rejected(self):
        geom = make_valid_geometry("cand-1")
        # Cannot construct invalid ActorContext — test at API level
        with pytest.raises(ValueError, match="is_verified"):
            ActorContext(owner_id="x", is_verified=False)

    def test_empty_owner_id_rejected(self):
        with pytest.raises(ValueError, match="owner_id"):
            ActorContext(owner_id="", is_verified=True)


class TestWrongProjectOrJob:
    def test_job_project_mismatch_raises(self):
        geom = make_valid_geometry("cand-1")
        # job says project "proj-X", request says "proj-1"
        bad_job = make_job_ref(project_id="proj-X")
        req = make_selection_request(geom, job_ref=bad_job)
        with pytest.raises(SelectionError, match="project"):
            _do_select(req, geom)


class TestInvalidJobState:
    def test_running_job_rejected(self):
        geom = make_valid_geometry("cand-1")
        bad_job = make_job_ref(state="RUNNING")
        req = make_selection_request(geom, job_ref=bad_job)
        with pytest.raises(InvalidJobStateError):
            _do_select(req, geom)

    def test_failed_job_rejected(self):
        geom = make_valid_geometry("cand-1")
        bad_job = make_job_ref(state="FAILED")
        req = make_selection_request(geom, job_ref=bad_job)
        with pytest.raises(InvalidJobStateError):
            _do_select(req, geom)


class TestAlternativeNotInJob:
    def test_candidate_not_in_job_rejected(self):
        geom = make_valid_geometry("cand-1")
        req = make_selection_request(geom)
        # Job has only "cand-other"
        with pytest.raises(AlternativeNotInJobError):
            _do_select(req, geom, job_cands=frozenset(["cand-other"]))


class TestCandidateGeometryIdentity:
    def test_matching_hash_does_not_override_wrong_candidate_identity(self):
        # Canonical D06 hash intentionally does not encode candidate_id.
        # Two candidates can share shape/hash, but cannot share selection identity.
        geom = make_valid_geometry("cand-1")
        unrelated = make_valid_geometry("cand-other")
        assert geom.geometry_hash == unrelated.geometry_hash
        req = make_selection_request(geom)
        with pytest.raises(GeometryMismatchError, match="candidate_id"):
            _do_select(req, unrelated)


class TestStaleRevisions:
    def test_stale_land_revision_rejected(self):
        geom = make_valid_geometry("cand-1")
        req = make_selection_request(geom)
        stale_land = make_land_rev("land-rev-OLD")
        # Request has land-rev-1, current is land-rev-CURRENT
        current_land = RevisionRef(revision_id="land-rev-CURRENT", revision_type="land")
        with pytest.raises(StaleRevisionError, match="land"):
            select_alternative(req, geom, VALID_JOB_CANDS, current_land, make_req_rev())

    def test_stale_requirements_revision_rejected(self):
        geom = make_valid_geometry("cand-1")
        req = make_selection_request(geom)
        current_req = RevisionRef(revision_id="req-rev-CURRENT", revision_type="requirements")
        with pytest.raises(StaleRevisionError, match="Requirements"):
            select_alternative(req, geom, VALID_JOB_CANDS, make_land_rev(), current_req)


class TestGeometryHashMismatch:
    def test_tampered_request_hash_rejected(self):
        geom = make_valid_geometry("cand-1")
        req = make_selection_request(geom)
        import dataclasses
        bad_req = dataclasses.replace(req, geometry_hash="a" * 64)  # valid hex-len, wrong value
        with pytest.raises(GeometryMismatchError):
            _do_select(bad_req, geom)


class TestUntrustedEvidence:
    def test_untrusted_evidence_raises_on_construction(self):
        with pytest.raises(ValueError, match="trusted"):
            ValidationEvidence(
                evidence_id="ev-bad",
                candidate_id="cand-1",
                geometry_hash="abc",
                passed=True,
                validator_version="v1",
                is_trusted=False,
            )

    def test_failing_evidence_rejected(self):
        geom = make_valid_geometry("cand-1")
        failing_ev = ValidationEvidence(
            evidence_id="ev-fail",
            candidate_id="cand-1",
            geometry_hash=geom.geometry_hash,
            passed=False,
            validator_version="v1",
            is_trusted=True,
        )
        req = make_selection_request(geom, evidence=failing_ev)
        with pytest.raises(UntrustedEvidenceError, match="did NOT pass"):
            _do_select(req, geom)

    def test_evidence_wrong_candidate_rejected(self):
        geom = make_valid_geometry("cand-1")
        wrong_ev = make_trusted_evidence(
            candidate_id="cand-OTHER",
            geometry_hash=geom.geometry_hash,
        )
        req = make_selection_request(geom, evidence=wrong_ev)
        with pytest.raises(UntrustedEvidenceError, match="candidate_id"):
            _do_select(req, geom)

    def test_evidence_stale_hash_rejected(self):
        geom = make_valid_geometry("cand-1")
        stale_ev = make_trusted_evidence(
            candidate_id="cand-1",
            geometry_hash="stale" * 12,  # 60 chars but wrong hash
        )
        # Need to fix the evidence hash to be a valid hex-looking string
        import hashlib
        stale_hash = hashlib.sha256(b"old geometry").hexdigest()
        stale_ev2 = ValidationEvidence(
            evidence_id="ev-stale",
            candidate_id="cand-1",
            geometry_hash=stale_hash,
            passed=True,
            validator_version="v1",
            is_trusted=True,
        )
        req = make_selection_request(geom, evidence=stale_ev2)
        with pytest.raises(UntrustedEvidenceError, match="stale"):
            _do_select(req, geom)


# ---------------------------------------------------------------------------
# Restored security tests (session 5)
# ---------------------------------------------------------------------------

class TestPendingJobRejected:
    def test_pending_job_rejected(self):
        """PENDING state is not SUCCEEDED — must be rejected."""
        geom = make_valid_geometry("cand-1")
        pending_job = make_job_ref(state="PENDING")
        req = make_selection_request(geom, job_ref=pending_job)
        with pytest.raises(InvalidJobStateError):
            _do_select(req, geom)


class TestEmptyCandidateId:
    def test_empty_candidate_id_in_job_set_rejected(self):
        """An empty string candidate_id cannot satisfy job membership check."""
        geom = make_valid_geometry("cand-1")
        req = make_selection_request(geom)
        # job_cands does not contain "cand-1" (only an empty entry)
        with pytest.raises(AlternativeNotInJobError):
            _do_select(req, geom, job_cands=frozenset([""]))


class TestOwnerIdFromServerContext:
    def test_selection_owner_id_comes_from_verified_context_not_client(self):
        """
        The SelectedAlternativeRef.owner_id must equal actor.owner_id,
        never from any client-supplied field on the request body.
        ActorContext enforces is_verified=True at construction; here we verify
        the return value owner_id matches the server-issued context, not any
        hypothetical client input.
        """
        actor = make_verified_actor(owner_id="server-owner-999")
        geom = make_valid_geometry("cand-1")
        req = make_selection_request(geom, actor=actor)
        ref = _do_select(req, geom)
        assert ref.owner_id == "server-owner-999"
        # Confirm it's not any other hardcoded or default value
        assert ref.owner_id != "owner-123"


class TestClientBypassViaFlag:
    def test_client_cannot_set_is_trusted_false_to_bypass(self):
        """
        is_trusted=False is rejected at ValidationEvidence construction time.
        There is no runtime path that allows an untrusted evidence record
        to be constructed and passed to select_alternative.
        """
        with pytest.raises(ValueError, match="trusted"):
            ValidationEvidence(
                evidence_id="ev-bypass",
                candidate_id="cand-1",
                geometry_hash=_SENTINEL_HASH,
                passed=True,
                validator_version="v1",
                is_trusted=False,
            )

    def test_client_cannot_set_is_verified_false_on_actor(self):
        """
        is_verified=False is rejected at ActorContext construction time.
        No bypass path exists for unverified actors.
        """
        with pytest.raises(ValueError, match="is_verified"):
            from app.plans.d06.contracts import ActorContext
            ActorContext(owner_id="attacker", is_verified=False)
