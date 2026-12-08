"""Permanent internal-token secret model (M29): group-readable 0440 file, fail closed with a diagnosis."""
import json
import logging
import os
import subprocess
import sys
from pathlib import Path

import pytest

from app.internal.auth import InternalAuth, secret_file_diagnostic

TOKEN = "synthetic-python-internal-token-0123456789abcdef"


def test_readable_secret_file_is_used(monkeypatch, tmp_path):
    f = tmp_path / "token"
    f.write_text(TOKEN + "\n")
    os.chmod(f, 0o440)
    monkeypatch.setenv("BUILDMIND_PY_INTERNAL_TOKENS_FILE", str(f))
    monkeypatch.delenv("BUILDMIND_PY_INTERNAL_TOKENS", raising=False)
    assert InternalAuth.from_environment().check(TOKEN) is None


def test_missing_file_fails_closed_and_logs_a_diagnosis_without_contents(monkeypatch, tmp_path, caplog):
    monkeypatch.setenv("BUILDMIND_PY_INTERNAL_TOKENS_FILE", str(tmp_path / "absent"))
    monkeypatch.delenv("BUILDMIND_PY_INTERNAL_TOKENS", raising=False)
    with caplog.at_level(logging.ERROR, logger="buildmind.internal.auth"):
        auth = InternalAuth.from_environment()
    assert auth.check(TOKEN) == "AUTH_NOT_CONFIGURED"
    assert "TOKEN_FILE_UNREADABLE" in caplog.text and "ENOENT" in caplog.text


# Only this scenario needs root (to chown the file and to become uid 10001). It runs in its own short-lived process,
# either because pytest is already root or, when explicitly allowed, through non-interactive sudo.
_IS_ROOT = os.geteuid() == 0
_MAY_SUDO = os.environ.get("BUILDMIND_TEST_ALLOW_SUDO") == "1"

_PERMISSION_SCENARIO = r"""
import json, os, shutil, subprocess, sys, tempfile
source, token = sys.argv[1], sys.argv[2]
probe = ("import os,sys;from app.internal.auth import secret_file_diagnostic as s\n"
         "try:\n open(sys.argv[1]).read();print('READ')\nexcept OSError as e:\n print(s(sys.argv[1],'X',e)['hint'])")
with tempfile.TemporaryDirectory() as d:
    # A world-readable copy of the code, so uid 10001 does not depend on the permissions of the checkout.
    shutil.copytree(os.path.join(source, "app"), os.path.join(d, "app"), ignore=shutil.ignore_patterns("__pycache__"))
    subprocess.run(["chmod", "-R", "u=rwX,go=rX", d], check=True)
    path = os.path.join(d, "token")
    with open(path, "w") as fh:
        fh.write(token)
    os.chown(path, 0, 10900)
    os.chmod(path, 0o440)

    def run(groups):
        done = subprocess.run([sys.executable, "-B", "-c", probe, path], cwd=d, env={**os.environ, "PYTHONPATH": d},
                              capture_output=True, text=True, user=10001, group=10001, extra_groups=groups, check=True)
        return done.stdout.strip()

    print(json.dumps({"alone": run([]), "member": run([10900])}))
"""


@pytest.mark.skipif(not (_IS_ROOT or _MAY_SUDO), reason="needs root, or BUILDMIND_TEST_ALLOW_SUDO=1 with passwordless sudo")
def test_group_model_grants_exactly_the_group_member():
    """Real permission check: 0440 root:<gid> is unreadable for uid 10001 alone and readable once it joins <gid>."""
    argv = [sys.executable, "-I", "-B", "-c", _PERMISSION_SCENARIO, str(Path(__file__).resolve().parents[2]), TOKEN]
    if not _IS_ROOT:
        # sudo drops LD_LIBRARY_PATH, which a relocated CPython (as on CI runners) needs to start.
        argv = ["sudo", "-n", "env", f"LD_LIBRARY_PATH={os.environ.get('LD_LIBRARY_PATH', '')}", *argv]
    done = subprocess.run(argv, capture_output=True, text=True, timeout=60, check=False)
    assert done.returncode == 0, done.stderr
    result = json.loads(done.stdout)
    assert "group_add" in result["alone"]
    assert result["member"] == "READ"
    assert secret_file_diagnostic("/nonexistent", "X")["hint"].startswith("secret file path")
