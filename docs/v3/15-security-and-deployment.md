# 15 — Security and Deployment (V3)

## Permanent Python internal-token permission fix (replaces the local ACL repair)
| Element | Implementation |
| --- | --- |
| File permissions | `python_internal_token`: mode **0440**, group = dedicated secrets gid (`BM_SECRETS_GID`, default 10900), directory 0750. Created or rotated by `deploy/portable/provision-python-secret.sh` (token from `openssl rand -hex 32`, never printed) |
| Container access | `python-services` stays non-root (`bmpy`, uid 10001), `read_only`, `cap_drop: ALL`, `no-new-privileges`; it gains only supplementary group `BM_SECRETS_GID` via compose `group_add` (portable and staging compose) |
| Failure behaviour | Still fail-closed (503 `AUTH_NOT_CONFIGURED`), now with a logged diagnosis: errno, process uid/gid/groups, file owner/mode and a hint. Never the contents (`app/internal/auth.py: secret_file_diagnostic`) |
| Evidence | `tests/v3/test_internal_secret_file.py`: real kernel check as uid 10001 (denied without the group, readable with it), missing-file diagnosis, readable-file use. Executed here (as root, so the privileged scenario ran) |

WSL steps: `BM_STATE=<state dir> deploy/portable/provision-python-secret.sh`, then remove the old ACL entries (`setfacl -b <file>`) and restart
`python-services`; `docker compose logs python-services` must not show `internal token file rejected`.

## Unchanged and still to verify on WSL
JWT, OTP, refresh tokens, ownership, CORS, rate limiting: .NET suites (BL-01). mTLS between API and Python is configured in the portable compose and is unchanged.
