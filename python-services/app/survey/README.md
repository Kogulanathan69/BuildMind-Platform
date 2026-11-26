# Survey module

**Owner: M2 — Survey and Land.** M6 is the custodian of `app/main.py` and shared Python dependencies. Register M2 routers through that custodian; do not create a second FastAPI application.

## Implemented in this module

- Strict provisional Pydantic contracts for survey metadata, source references, extracted values, extraction state and draft boundary measurements.
- Readable PDF text extraction using `pypdf`, preserving original one-based page numbers.
- Conservative extraction of explicitly labelled boundary lengths, lot/block references and reported areas.
- Conflicting boundary measurements, lot references and reported areas are marked `REVIEW_REQUIRED`; the extraction result becomes `NEEDS_REVIEW`.
- Blank/scanned PDFs with no readable text return `NEEDS_REVIEW`; corrupt or encrypted PDFs return a truthful failure.
- No geometry is inferred from incomplete measurements.

## Implemented in the adjacent land-geometry module

- Shapely polygon validation and area/perimeter calculation.
- Explicit PyProj source-to-projected and projected-to-WGS84 transformations.
- CRS and coordinate range validation, metric units, ring normalization and WGS84 GeoJSON output.
- A FastAPI geometry router exists at `app/geometry/land/routes.py`.
- A C# `PythonLandGeometryValidator` adapter and authenticated Land API endpoint module exist.

## Integration status — not yet end-to-end

- `python-services/app/main.py` currently exposes only `/health`; the Survey extraction and Land geometry routers are not registered.
- No `/survey/extract` HTTP endpoint or C# extraction client is currently wired.
- C# survey upload/status endpoint code and an isolated private-file-storage adapter exist, but there is no `ISurveyRepository` persistence implementation in this snapshot.
- `SurveyFeatureRegistration` and `LandFeatureRegistration` are not called by the API composition root in `Program.cs`; production route/DI wiring requires M4 coordination.
- Survey extraction results are not durably persisted and no background processing queue is implemented.
- The upload validator accepts PDF/JPEG/PNG, but the extraction implementation currently reads readable PDFs only.
- OCR, image extraction, geocoding and authoritative survey verification are not implemented.
- Supported formats, reliability, quotas, page limits, OCR, storage and geometry tolerances remain subject to open decision G05 and owner review.

## Safety and interpretation

- Missing values remain unknown; the system does not invent measurements, coordinates or a georeferenced polygon.
- Extracted values retain source file/page/reference text and require user review where conflicts are detected.
- Geometry validation does not establish land ownership, survey authenticity, legal boundary status or regulatory compliance.
- Synthetic fixtures are used for tests. Do not commit real survey documents or customer data.

## Relevant tests

Run from `python-services`:

```powershell
py -3.13 -m pytest tests/test_survey_*.py tests/test_land_*.py -q
```

The tests establish behaviour for the supplied synthetic fixtures only. They do not establish OCR accuracy, real-world survey coverage or end-to-end service integration.
