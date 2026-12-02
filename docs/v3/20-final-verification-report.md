# 20 — Verification Report (running log)

Only executed results are recorded. Environment: cloud workspace, Python 3.13.18, Node 22.23.5, Angular 22.3.0. No .NET (BL-01).

## 2026-12-02, Phase A baseline (checkpoints a192409 / 4b29f0c)
| Suite | Result |
| --- | --- |
| python-services `pytest -q` (root) | 1430 passed, 2 failed (`test_ocr_sandbox`: root guard by design) |
| OCR sandbox as non-root user | 11 passed |
| rag-service `pytest -q` | 260 passed |
| Angular `ng test --watch=false` | 927 passed, 88 files |
| Angular typecheck / lint / format:check / check:tokens / check:contrast / build / build:mock | exit 0 (all) |
| Baseline drawing package render (engine fixture → `drawingSheets`) | 8 A3 pages, `pdfinfo` valid; inspected visually |
| .NET build/test | NOT RUN (BL-01) |

## 2026-12-02, after B1 + B2 (backend 4d950ff)
| Suite | Result |
| --- | --- |
| python-services `pytest -q` (root) | **1459 passed**, 2 failed (same OCR root guard). Delta +27 tests, 0 regressions |
| `pytest tests/v3` | 28 passed |
| rag-service | unchanged code |
| Frontend | unchanged code |
