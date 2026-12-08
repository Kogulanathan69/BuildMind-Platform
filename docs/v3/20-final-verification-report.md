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

## 2026-12-02, after Phase B3/C1/D1 slice (backend 883d767+, frontend 9f40945)
| Suite | Result |
| --- | --- |
| python-services `pytest -q` (root) | **1482 passed**, 2 failed (OCR root guard; 11/11 pass non-root earlier). Delta vs B2: +23 tests |
| `pytest tests/v3` | 52 passed (corrected: an earlier draft of this table said 53) |
| Angular `npm run verify` | typecheck, lint, format, tokens, contrast, **936/936 tests (89 files)**, build, build:mock: EXIT 0 |
| DXF (V3 sample) via `ezdxf.recover.readfile` | 0 errors, 0 fixes, `$INSUNITS`=6; POLYLINE 103, LINE 138, ARC 12, CIRCLE 5, TEXT 29 |
| SVG (V3 sample) via `xml.etree` | parses, 159 elements |
| PDF (V3 sample) `pdfinfo`/`pdftotext` | 8 A3 pages; "m²", marks, mm dims present in the text layer; visual inspection done (site, plan, elevations, sections, schedules) |
| .NET (`1207ad8` C# + test) | NOT RUN (BL-01): run `dotnet test tests/BuildMind.Application.UnitTests --filter SiteContextV3MapperTests` on WSL |

## 2026-12-02, continuation (backend ef662d5+, frontend fd88761)
| Suite | Result |
| --- | --- |
| python-services `pytest -q` (root) | **1489 passed**, 2 failed (OCR root guard, by design) |
| `pytest tests/v3` | 59 passed |
| Angular `npm run verify` | **938/938 tests (89 files)**, typecheck, lint, format, tokens, contrast, build, build:mock: EXIT 0 |
| DXF V3 sample (ezdxf) | 0 errors, 0 fixes, `$INSUNITS`=6; marks D1–D5, W1–W4 on A-ANNO-IDEN; all dimension texts integer mm |
| PDF V3 sample | 8 A3 sheets; elevations and sections at exact 1:100; visual inspection of site, plan, elevations, sections, schedules |
| .NET (`1207ad8`, `8b6e9ad`) | NOT RUN (BL-01); see doc 21 |

## 2026-12-02, continuation 3 (backend 6c7d244+, frontend 9b5fbbc)
| Suite | Result |
| --- | --- |
| python-services `pytest -q` (root) | **1495 passed**, 2 failed (OCR root guard) |
| internal-secret kernel test (root-run, uid 10001 ± gid 10900) | passed |
| Angular `npm run verify` | **938/938**, all gates, both builds: EXIT 0 |
| PDF sample | site plan with parking bay + path from the python planner; schedules wrap (no truncation); inspected |
| .NET | NOT RUN (BL-01) |

## 2026-12-02, continuation 4
| Suite | Result |
| --- | --- |
| Angular `npm run verify` after BL-14 | 938/938, all gates: EXIT 0 |
| Python | unchanged code since 1495 passed |
| .NET | NOT RUN (BL-01) |


## Session 3 — results executed in this session (2026-12-03)

Historical numbers above are NOT part of this run.

| Suite | Command | Result |
| --- | --- | --- |
| python-services (root) | `pytest -q tests` | **1570 passed, 2 failed** (OCR sandbox refuses root by design) — `logs/python-services-pytest.txt` |
| python OCR sandbox (non-root user) | `su claude -c 'pytest tests/captain/test_ocr_sandbox.py'` | **11 passed** — `logs/python-ocr-nonroot.txt` |
| rag-service | `pytest -q tests` | **260 passed** — `logs/rag-service-pytest.txt` |
| Angular | `npm run verify` | **952/952 tests**, typecheck, lint, format, tokens, contrast, production + mock builds — `logs/frontend-npm-verify.txt` |
| .NET Domain + Application | offline harness `dotnet build -c Release` | **0 errors, 0 warnings** — `logs/dotnet-domain-application-compile.txt` |
| .NET V3 application checks | `tests/BuildMind.V3.OfflineChecks` | **18 passed, 0 failed** — `logs/dotnet-v3-offline-checks.txt` |
| .NET syntax (all changed .cs) | Roslyn parser | 16 files OK — `logs/dotnet-roslyn-syntax-check.txt` |
| DXF independent validation | ezdxf audit of scenario DXFs | **0 errors, 0 fixes** (A, B, C, D, F) — `samples/acceptance-scenarios.json` |
| .NET Infrastructure/API/xUnit, EF migration, MySQL, Docker, live journey | — | **BLOCKED** (NuGet 403; no DB/Docker) |

Skipped / deselected: none. Blocked: as listed. No result here is combined with historical numbers.


## Session 4 — results executed in this session (2026-12-03; backend `3f65360`, frontend `de56bf7`)

Historical numbers above are NOT part of this run. Logs are in the package `logs/` folder.

| Suite | Command | Result |
| --- | --- | --- |
| python-services (root) | `pytest -q tests` | **1582 passed, 2 failed** (OCR sandbox refuses root by design) — `logs/python-services-pytest.txt` |
| python OCR sandbox (non-root) | `su claude -c 'pytest tests/captain/test_ocr_sandbox.py'` | **11 passed** — `logs/python-ocr-nonroot.txt` |
| rag-service | `pytest -q tests` | **260 passed** — `logs/rag-service-pytest.txt` |
| Angular | `npm run verify` | **961/961 tests (95 files)**, typecheck, lint, format, tokens, contrast, production + mock builds: EXIT 0 — `logs/frontend-npm-verify.txt` |
| .NET Domain + Application | offline harness `dotnet build -c Release` | **0 errors, 0 warnings** — `logs/dotnet-domain-application-compile.txt` |
| .NET V3 application checks (offline shim, not xUnit) | `tests/BuildMind.V3.OfflineChecks` | **23 passed, 0 failed** — `logs/dotnet-v3-offline-checks.txt` |
| .NET syntax (17 changed .cs since E3) | Roslyn **parser only** — not compilation | 17 OK — `logs/dotnet-roslyn-syntax-check.txt` |
| DXF independent validation | `ezdxf.recover` on 6 scenario DXFs | **0 errors, 0 fixes** — `logs/dxf-ezdxf-audit.txt` |
| PDF | `pdfinfo` / `pdffonts` / `pdftotext` on 12 PDFs | true A1/A3 sizes, all fonts embedded; every A1 is **one sheet** and contains the per-rule evidence table labelled synthetic — `logs/pdf-info.txt` |
| Screenshots | Playwright on the **mock (demo) build** | 12 PNGs — demo data, not live evidence — `screenshots/` |
| .NET Infrastructure/API, official xUnit, EF migration, MySQL, Docker, live journey, Angular live | `tools/v3/wsl-verify.sh` | **NOT RUN — BLOCKED** (NuGet 403; no DB/Docker in this environment) |

Skipped / deselected: none. No result here is combined with historical numbers.


## Session 5 — results executed in this session (2026-12-03; backend `HEAD`, frontend `cfa3185`)

Earlier sections are historical. Nothing below is combined with them, and nothing ran against a database, Docker or
a compiled Infrastructure/API build.

| Suite | Command | Result |
| --- | --- | --- |
| python-services (root) | `pytest -q tests` | **1651 passed, 2 failed** (OCR sandbox refuses root by design) — `logs/python-services-pytest.txt` |
| python OCR sandbox (non-root) | `su claude -c 'pytest tests/captain/test_ocr_sandbox.py'` | **11 passed** — `logs/python-ocr-nonroot.txt` |
| rag-service | `pytest -q tests` | **260 passed** — `logs/rag-service-pytest.txt` |
| Angular | `npm run verify` | **986/986 tests**, typecheck, lint, format, tokens, contrast, production + mock builds: EXIT 0 — `logs/frontend-npm-verify.txt` |
| .NET Domain + Application | offline harness `dotnet build -c Release` | **0 errors, 0 warnings** — `logs/dotnet-domain-application-compile.txt` |
| .NET V3 application checks (offline shim, **not** xUnit) | `tests/BuildMind.V3.OfflineChecks` | **26 passed, 0 failed** — `logs/dotnet-v3-offline-checks.txt` |
| .NET syntax (13 changed .cs since E4) | Roslyn **parser only** — not compilation | 13 OK — `logs/dotnet-roslyn-syntax-check.txt` |
| V3 performance benchmarks | `tools/v3/benchmark.py --repeats 3` | measured per scenario — `logs/v3-benchmarks.json` |
| DXF independent validation | `ezdxf.recover` on 9 scenario DXFs | **0 errors** — `logs/dxf-ezdxf-audit.txt` |
| PDF | `pdfinfo` / `pdffonts` on 18 PDFs | true A1/A3 sizes, all fonts embedded — `logs/pdf-info.txt` |
| Screenshots | Playwright on the **mock (demo) build**, 10 specs | 21 PNGs including evidence at 360/390/768/1024/1440/1920 px — `screenshots/` |
| Official dependency restore | `dotnet restore BuildMind.sln` | **FAILED — NU1301, proxy 403** (BL-01), confirmed once and not retried |
| .NET Infrastructure/API build, official xUnit, EF migration, MySQL, Docker, live journey, Angular live | `tools/v3/wsl-verify.sh` | **NOT RUN — BLOCKED** |

Measured benchmark medians (same machine, synthetic fixtures; not a capacity estimate): compact house 0.6 s,
irregular parcel 1.6 s, multi-storey L/courtyard/U 1.4–1.7 s generation, with a full A1+A3+DXF+SVG package build of
1.1–1.4 s. Narrow-parcel scenarios are INFEASIBLE in 40–50 ms and produce no drawings.
