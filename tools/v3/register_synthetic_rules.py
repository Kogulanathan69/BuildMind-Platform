"""Register and publish the SYNTHETIC test rule set (python-services/tests/v3/fixtures.full_synthetic_set) through the
admin V3 rule-review API (WSL stage 9). Synthetic rules only: they are labelled `synthetic: true`, document
SYNTHETIC-FIXTURE, and are NOT regulations. Real rules stay on hold (STEP 8B / G06).

Two administrator accounts are required (the registering admin cannot publish). Credentials come from the environment
only and are never printed: BM_ADMIN_EMAIL / BM_ADMIN_PASSWORD (registers) and BM_ADMIN2_EMAIL / BM_ADMIN2_PASSWORD
(publishes). Exit 0 only if every version ends PUBLISHED.
Usage: python3 tools/v3/register_synthetic_rules.py http://127.0.0.1:5180
"""
import json
import os
import sys
import urllib.error
import urllib.request

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.join(HERE, "..", "..", "python-services"))
from tests.v3.fixtures import full_synthetic_set  # noqa: E402

BASE = (sys.argv[1] if len(sys.argv) > 1 else "http://127.0.0.1:5180").rstrip("/")


def call(method, path, body=None, token=None):
    data = json.dumps(body).encode() if body is not None else None
    headers = {"Content-Type": "application/json"} if data else {}
    if token:
        headers["Authorization"] = "Bearer " + token
    try:
        with urllib.request.urlopen(urllib.request.Request(BASE + path, data, headers, method=method), timeout=60) as r:
            return r.status, json.loads(r.read() or b"null")
    except urllib.error.HTTPError as e:
        raw = e.read()
        return e.code, json.loads(raw) if raw[:1] in (b"{", b"[") else raw.decode(errors="replace")


def login(prefix):
    email, password = os.environ.get(prefix + "_EMAIL"), os.environ.get(prefix + "_PASSWORD")
    if not (email and password):
        sys.exit(f"{prefix}_EMAIL / {prefix}_PASSWORD not set")
    status, body = call("POST", "/api/v1/auth/login", {"email": email, "password": password})
    if status != 200:
        sys.exit(f"{prefix} login failed ({status})")
    return body["accessToken"]


def main():
    registrar, publisher = login("BM_ADMIN"), login("BM_ADMIN2")
    failures = 0
    for rule in full_synthetic_set():
        payload = json.loads(rule.model_dump_json())
        payload.pop("publication", None)
        status, body = call("POST", "/api/v1/admin/v3/rules", payload, registrar)
        if status == 409 and isinstance(body, dict) and body.get("code") == "RULE_VERSION_EXISTS":
            print(f"EXISTS   {rule.ruleId} v{rule.version}")
            continue
        if status != 201:
            print(f"FAIL     register {rule.ruleId}: HTTP {status} {body}")
            failures += 1
            continue
        rid = body["id"]
        status, _ = call("POST", f"/api/v1/admin/v3/rules/{rid}/publish", {"note": "synthetic verification set"}, registrar)
        if status != 409:
            print(f"FAIL     two-person rule not enforced for {rule.ruleId} (HTTP {status})")
            failures += 1
        status, _ = call("POST", f"/api/v1/admin/v3/rules/{rid}/publish", {"note": "synthetic verification set"}, publisher)
        print(("PUBLISHED" if status == 200 else f"FAIL     publish HTTP {status}") + f" {rule.ruleId} v{rule.version}")
        failures += status != 200
    status, listed = call("GET", "/api/v1/admin/v3/rules", token=registrar)
    published = [r for r in listed if r.get("publication") == "PUBLISHED"] if status == 200 else []
    print(f"listed={len(listed) if isinstance(listed, list) else status} published={len(published)} failures={failures}")
    return 1 if failures or status != 200 else 0


if __name__ == "__main__":
    sys.exit(main())
