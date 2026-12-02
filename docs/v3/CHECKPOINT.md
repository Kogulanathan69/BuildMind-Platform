# V3 Development Checkpoint

**Updated:** 2026-12-02 · **Phase:** A complete → B in progress

## Repositories
| Repo | Branch | Base checkpoint |
| --- | --- | --- |
| backend | `feature/regulation-driven-architectural-v3` | `a192409c9d5b4f555f351139530873cbc9d39c27` |
| frontend | `feature/regulation-driven-architectural-v3-ui` | `4b29f0c06a98c3e96125edc626f417b0d5bd5608` |

Restore: `git clone <bundle> -b <branch>` from the handover bundles (SHA-256 verified in `SHA256SUMS.txt`). Remotes removed; nothing pushed.

## Completed
- Phase A: M00 audit (`01`), M33 gap analysis (`02`), plan + dependency graph (`00`), blocker register (`18`), module register (`19`).

## Tests executed (this environment)
| Suite | Result |
| --- | --- |
| python-services `pytest -q` (root) | 1430 passed, 2 failed (OCR root guard, by design) |
| python-services OCR sandbox as non-root | 11 passed |
| rag-service `pytest -q` | 260 passed |
| Angular `ng test --watch=false` | 927 passed (88 files) |
| Angular typecheck, lint, format:check, check:tokens, check:contrast, build, build:mock | all exit 0 |
| .NET | BLOCKED (BL-01) |

## Next exact task
B1. Add `python-services/app/regulations/v3/` with the approved rule model (`rules.py`), the applicability resolver (`applicability.py`) and tests.
Then B2: `app/geometry/envelope_v3.py` (edge-role setbacks, road reservation, easements, coverage/FAR/height capacity, evidence).
