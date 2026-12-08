"""V3 live journey (WSL verification items 9, 11, 12, 13, 14) against a real local stack.

Runs the existing Captain journey phases 2-3 (users, project, requirements, land, generation) with the API started in V3
mode, then exercises the V3 routes: revisions, per-rule evidence, validated edit + optimistic concurrency, refinement
proposal/confirm, server-side artifacts, checksum + geometry-hash verified downloads, cross-user isolation, architect
review without any approval state. Synthetic data only; exits 0 only when every check passes. Nothing is mocked: a
missing route or field is a FAIL, never a skip.

Usage: python3 tools/v3/v3_journey.py http://127.0.0.1:5180 [--evidence DIR]
"""
import hashlib
import json
import os
import sys
import time
import uuid

sys.path.insert(0, os.path.join(os.path.dirname(__file__), "..", "captain"))
sys.argv = [a for a in sys.argv]  # smoke_journey reads BASE from argv
import smoke_journey as sj  # noqa: E402

call, check, state = sj.call, sj.check, sj.state
EVIDENCE = sys.argv[sys.argv.index("--evidence") + 1] if "--evidence" in sys.argv else None


def save(name, data):
    if EVIDENCE:
        os.makedirs(EVIDENCE, exist_ok=True)
        mode = "wb" if isinstance(data, bytes) else "w"
        with open(os.path.join(EVIDENCE, name), mode) as f:
            f.write(data if isinstance(data, bytes) else json.dumps(data, indent=2, default=str))


def plan_ids(job):
    out = []
    for c in job.get("candidates", []):
        g = c.get("geometry") if isinstance(c.get("geometry"), dict) else {}
        pid = g.get("planId") or c.get("planId")
        if pid:
            out.append(pid)
    return out


def v3():
    a, b, pid = state["alice"]["access"], state["bob"]["access"], state["project"]
    # WP06: the buildable envelope of this project, bound to the land revision it was computed from.
    status, env, _ = call("GET", f"/api/v1/v3/projects/{pid}/envelope", token=a)
    save("envelope.json", env)
    check("envelope returns drawable layers for the confirmed land", status == 200
          and isinstance(env.get("envelope", {}).get("layers", {}).get("parcel"), list), status)
    check("envelope names its land revision and rule set", status == 200 and env.get("landRevisionId") and env.get("ruleSetVersion"), status)
    check("envelope draws no band for a constraint that is not established",
          status == 200 and all(b.get("ruleId") for b in env["envelope"]["layers"]["setbacks"]), status)
    status, _, _ = call("GET", f"/api/v1/v3/projects/{pid}/envelope", token=b)
    check("cross-user envelope hidden (404)", status == 404, status)

    status, job, _ = call("GET", f"/api/v1/projects/{pid}/generation-jobs/{state['job']}", token=a)
    check("V3 job reports bm-architectural-engine/3", "bm-architectural-engine/3" in json.dumps(job), status)
    ids = plan_ids(job)
    if not check("generation candidates expose V3 plan ids", bool(ids), status):
        return
    # WP08 / WP07: the recorded outcome of the run, and the alternatives it produced.
    status, outcome, _ = call("GET", f"/api/v1/v3/projects/{pid}/generation-jobs/{state['job']}/outcome", token=a)
    save("generation-outcome.json", outcome)
    check("V3 outcome recorded with its contract and engine", status == 200
          and outcome.get("contractVersion", "").startswith("bm-generation-result/3") and outcome.get("engineVersion") == "v3", status)
    status, alts, _ = call("GET", f"/api/v1/v3/projects/{pid}/generation-jobs/{state['job']}/alternatives", token=a)
    save("alternatives.json", alts)
    check("alternatives are listed for the finished job", status == 200 and isinstance(alts, list) and alts, status)
    check("each alternative carries its own figures", status == 200 and all(
        set(x) >= {"strategy", "footprint", "grossFloorAreaM2", "requirementsStatus", "evidenceStatus"} for x in alts), status)
    status, table, _ = call("GET", f"/api/v1/v3/projects/{pid}/generation-jobs/{state['job']}/alternatives/comparison", token=a)
    check("comparison keeps quality apart from compliance", status == 200 and table.get("qualityIsNotCompliance") is True, status)
    status, _, _ = call("GET", f"/api/v1/v3/projects/{pid}/generation-jobs/{state['job']}/alternatives", token=b)
    check("cross-user alternatives hidden (404)", status == 404, status)

    base = f"/api/v1/v3/projects/{pid}/plans/{ids[0]}"
    status, revs, _ = call("GET", f"{base}/revisions", token=a)
    check("V3 revision 1 persisted by generation", status == 200 and isinstance(revs, list) and revs and revs[0].get("revision") == 1, status)
    status, _, _ = call("GET", f"{base}/revisions", token=b)
    check("cross-user revisions hidden (404)", status == 404, status)
    status, rev1, _ = call("GET", f"{base}/revisions/1", token=a)
    save("revision-1.json", rev1)
    status, ev, _ = call("GET", f"{base}/revisions/1/evidence", token=a)
    save("evidence-r1.json", ev)
    check("per-rule evidence bound to revision 1 hash", status == 200 and ev.get("geometryIntegrityHash") == rev1.get("integrityHash"), status)
    check("evidence labelled synthetic", status == 200 and "SYNTHETIC" in json.dumps(ev).upper(), status)

    rooms = [s for f in rev1["geometry"]["floors"] for s in f["spaces"] if s.get("category") == "ROOM"]
    rename = {"op": "RENAME_ROOM", "spaceId": rooms[0]["id"], "level": 0, "name": "Journey room"}
    status, edit, _ = call("POST", f"{base}/edits", {"expectedRevision": 1, "operations": [rename]}, token=a)
    save("edit.json", edit)
    check("validated edit creates revision 2", status in (200, 201) and json.dumps(edit).find('"revision": 2') >= 0, status)
    status, stale, _ = call("POST", f"{base}/edits", {"expectedRevision": 1, "operations": [rename]}, token=a)
    check("stale expectedRevision rejected (409)", status == 409, status)
    status, _, _ = call("POST", f"{base}/edits", {"expectedRevision": 2, "operations": [rename]}, token=b)
    check("cross-user edit hidden (404)", status == 404, status)

    status, ref, _ = call("POST", f"{base}/refinements", {"expectedRevision": 2, "request": "make the first bedroom a little larger"}, token=a)
    save("refinement.json", ref)
    check("refinement returns a labelled proposal (AI or rule fallback)", status in (200, 201) and ("fallback" in json.dumps(ref) or "ai:" in json.dumps(ref)), status)
    interpreter = ref.get("interpreter", "")
    if interpreter.startswith("ai:"):
        proposal = (ref.get("proposals") or [{}])[0]
        check("an AI proposal carries a before/after preview and needs confirmation",
              isinstance(proposal.get("preview", {}).get("rooms"), list) and proposal.get("requiresConfirmation") is True, status)
    else:
        check(f"rule fallback is labelled with its reason ({ref.get('fallbackReason')})", bool(ref.get("fallbackReason")), status)

    key = "journey-art-" + uuid.uuid4().hex[:10]
    status, aj, _ = call("POST", f"{base}/artifact-jobs", {"revision": 2, "kinds": ["PDF_A3", "PDF_A1", "DXF", "SVG"], "idempotencyKey": key}, token=a)
    check("artifact job accepted", status in (200, 201, 202) and aj.get("id"), status)
    job_view = aj
    for _ in range(90):
        status, job_view, _ = call("GET", f"/api/v1/v3/artifact-jobs/{aj['id']}", token=a)
        if job_view.get("state") in ("SUCCEEDED", "FAILED", "CANCELLED"):
            break
        time.sleep(2)
    save("artifact-job.json", job_view)
    if not check("artifact job SUCCEEDED", job_view.get("state") == "SUCCEEDED", status):
        return
    status, rev2, _ = call("GET", f"{base}/revisions/2", token=a)
    files = job_view.get("artifacts", [])
    check("artifacts present", len(files) >= 4, len(files))
    for f in files:
        status, data, headers = call("GET", f"/api/v1/v3/artifacts/{f['id']}/download", token=a)
        ok = status == 200 and isinstance(data, bytes) and hashlib.sha256(data).hexdigest() == f.get("sha256")
        check(f"download {f.get('fileName')}: sha256 matches", ok, status)
        check(f"download {f.get('fileName')}: geometry hash = revision 2", headers and headers.get("X-BuildMind-Geometry-Hash") == rev2.get("integrityHash"), status)
        if isinstance(data, bytes):
            save(f.get("fileName", f["id"]), data)
        status, _, _ = call("GET", f"/api/v1/v3/artifacts/{f['id']}/download", token=b)
        check(f"cross-user download denied (404) {f.get('fileName')}", status == 404, status)
    status, _, _ = call("GET", f"/api/v1/v3/artifacts/{files[0]['id']}/download")
    check("anonymous download rejected (401)", status == 401, status)

    architect = os.environ.get("BM_JOURNEY_ARCHITECT_TOKEN")
    architect_id = os.environ.get("BM_JOURNEY_ARCHITECT_ID")
    if not (architect and architect_id):
        check("architect review: BM_JOURNEY_ARCHITECT_TOKEN/ID provided (bootstrap an architect account)", False)
        return
    body = {"revision": 2, "artifactJobId": aj["id"], "architectId": architect_id, "explicitConsent": True, "policyVersion": "journey-v1"}
    status, review, _ = call("POST", f"{base}/reviews", body, token=a)
    check("review submitted for exact revision", status in (200, 201) and review.get("integrityHash") == rev2.get("integrityHash"), status)
    status, _, _ = call("POST", f"/api/v1/v3/reviews/{review['id']}/close", {"outcome": "APPROVED"}, token=architect)
    check("approval outcome does not exist (400)", status == 400, status)
    status, closed, _ = call("POST", f"/api/v1/v3/reviews/{review['id']}/close", {"outcome": "NO_FURTHER_COMMENTS"}, token=architect)
    check("architect closes with NO_FURTHER_COMMENTS + disclaimer", status == 200 and "Not a professional approval" in json.dumps(closed), status)


def main():
    sj.PHASES.clear()
    sj.PHASES.update({2, 3})
    for phase in (sj.phase2, sj.phase3, v3):
        print(f"--- {phase.__name__}")
        try:
            phase()
        except Exception as error:  # an unexpected shape is a failure, reported, never swallowed as a pass
            check(f"{phase.__name__} completed without exception ({type(error).__name__})", False)
            break
    failed = [n for n, ok in sj.results if not ok]
    print(f"\nV3 JOURNEY SUMMARY: {len(sj.results) - len(failed)} passed, {len(failed)} failed")
    save("summary.json", {"passed": len(sj.results) - len(failed), "failed": failed})
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main())
