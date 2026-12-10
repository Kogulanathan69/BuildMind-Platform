"""Internal service authentication for python-services (G11 pattern, adopted from rag-service/app/auth.py).

Same lead-approved per-service shared-secret design as rag-service (doc 31): the C# API sends the secret in
`X-BuildMind-Internal-Token`; up to two tokens allow rotation; comparison is constant-time; FAIL CLOSED (no token
configured => protected routes answer 503, never open access). Authentication can be disabled only when the service
environment is explicitly `development`. The services are deployed separately, so this small module is a per-service
copy rather than a shared import.
"""
import hmac
import errno
import logging
import os
import stat
from dataclasses import dataclass

AUTH_HEADER = "X-BuildMind-Internal-Token"
TOKENS_VARIABLE = "BUILDMIND_PY_INTERNAL_TOKENS"
MODE_VARIABLE = "BUILDMIND_PY_AUTH"
ENVIRONMENT_VARIABLE = "BUILDMIND_PY_ENVIRONMENT"
MIN_TOKEN_LENGTH = 32
MAX_TOKEN_LENGTH = 256
MAX_TOKENS = 2


def secret_file_diagnostic(path: str, code: str, error: OSError | None = None) -> dict:
    """Why a secret file cannot be used, without ever reading or exposing its contents.

    The permanent deployment model (docs/v3/15-security-and-deployment.md): the file is mode 0440, group-owned by a
    dedicated secrets group, and the non-root service joins that group (compose ``group_add``). No ACL is required.
    """
    info: dict = {"code": code, "path": path, "uid": os.geteuid(), "gid": os.getegid(), "groups": sorted(os.getgroups())}
    if error is not None:
        info["errno"] = errno.errorcode.get(error.errno or 0, str(error.errno))
    try:
        st = os.stat(path)
        info |= {"fileUid": st.st_uid, "fileGid": st.st_gid, "fileMode": oct(stat.S_IMODE(st.st_mode))}
        if st.st_gid not in info["groups"] and st.st_gid != info["gid"] and st.st_uid != info["uid"]:
            info["hint"] = "service is not in the secret file's group; add it with compose group_add"
        elif not st.st_mode & stat.S_IRGRP and st.st_uid != info["uid"]:
            info["hint"] = "secret file is not group-readable; provision it with mode 0440"
    except OSError:
        info["hint"] = "secret file path is missing or not traversable"
    return info


def _log_secret_problem(path: str, code: str, error: OSError | None = None) -> None:
    logging.getLogger("buildmind.internal.auth").error("internal token file rejected: %s", secret_file_diagnostic(path, code, error))


def _valid(token: str) -> bool:
    return MIN_TOKEN_LENGTH <= len(token) <= MAX_TOKEN_LENGTH and all(" " < c < "\x7f" for c in token)


@dataclass(frozen=True)
class InternalAuth:
    tokens: tuple[bytes, ...]
    required: bool = True

    @staticmethod
    def from_tokens(tokens, required: bool = True) -> "InternalAuth":
        values = list(tokens)
        if len(values) > MAX_TOKENS or not all(isinstance(t, str) and _valid(t) for t in values):
            raise ValueError(
                f"Internal tokens must be 1-{MAX_TOKENS} values of {MIN_TOKEN_LENGTH}-{MAX_TOKEN_LENGTH} printable characters"
            )
        return InternalAuth(tuple(t.encode("ascii") for t in values), required)

    @staticmethod
    def from_environment() -> "InternalAuth":
        mode = os.environ.get(MODE_VARIABLE, "required").strip().lower()
        raw = os.environ.get(TOKENS_VARIABLE, "")
        token_file = os.environ.get(TOKENS_VARIABLE + "_FILE", "").strip()
        if token_file:
            # Container secret file (e.g. /run/secrets/...). Unreadable or oversized files fail closed (no tokens).
            if raw.strip():
                raise RuntimeError(f"Set only one of {TOKENS_VARIABLE} and {TOKENS_VARIABLE}_FILE")
            try:
                if os.path.getsize(token_file) <= 64 * 1024:
                    with open(token_file, encoding="ascii") as handle:
                        raw = handle.read()
                else:
                    _log_secret_problem(token_file, "TOKEN_FILE_TOO_LARGE")
            except OSError as error:
                raw = ""
                _log_secret_problem(token_file, "TOKEN_FILE_UNREADABLE", error)
            except UnicodeDecodeError:
                raw = ""
                _log_secret_problem(token_file, "TOKEN_FILE_NOT_ASCII")
        tokens = [t.strip() for t in raw.replace("\n", ",").split(",") if t.strip()]
        if mode == "disabled" and os.environ.get(ENVIRONMENT_VARIABLE, "").strip().lower() != "development":
            raise RuntimeError(f"{MODE_VARIABLE}=disabled requires {ENVIRONMENT_VARIABLE}=development")
        return InternalAuth.from_tokens(tokens, required=(mode != "disabled"))

    def check(self, presented: str | None) -> str | None:
        """None when the request may proceed, otherwise the error code."""
        if not self.required:
            return None
        if not self.tokens:
            return "AUTH_NOT_CONFIGURED"
        candidate = (presented or "").encode("utf-8", errors="replace")
        matched = False
        for token in self.tokens:  # no early exit
            matched |= hmac.compare_digest(candidate, token)
        return None if matched else "UNAUTHENTICATED"


REQUIRED_WITHOUT_TOKENS = InternalAuth((), True)
