"""Permanent internal-token secret model (M29): group-readable 0440 file, fail closed with a diagnosis."""
import logging
import os
import subprocess
import sys
import tempfile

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


@pytest.mark.skipif(os.geteuid() != 0, reason="needs root to create an unprivileged user scenario")
def test_group_model_grants_exactly_the_group_member():
    """Real permission check: 0440 root:<gid> is unreadable for uid 10001 alone and readable once it joins <gid>."""
    with tempfile.TemporaryDirectory() as d:
        os.chmod(d, 0o755)
        path = os.path.join(d, "token")
        with open(path, "w") as fh:
            fh.write(TOKEN)
        os.chown(path, 0, 10900)
        os.chmod(path, 0o440)
        code = ("import os,sys;from app.internal.auth import secret_file_diagnostic as s\n"
                "try:\n open(sys.argv[1]).read();print('READ')\nexcept OSError as e:\n print(s(sys.argv[1],'X',e)['hint'])")
        env = {**os.environ, "PYTHONPATH": os.getcwd()}
        def run(groups):
            return subprocess.run([sys.executable, "-c", code, path], env=env, capture_output=True, text=True,
                                  user=10001, group=10001, extra_groups=groups).stdout.strip()
        assert "group_add" in run([])
        assert run([10900]) == "READ"
    assert secret_file_diagnostic("/nonexistent", "X")["hint"].startswith("secret file path")
