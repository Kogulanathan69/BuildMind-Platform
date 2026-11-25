# BuildMind â€” M2 D05 Land Persistence Handoff

## 1. Ownership and Branch

- Owning module: M2 â€” Survey and Land
- Workstream: D05 â€” Land Persistence
- Branch: feature/m2-survey-land-d05
- Commit: Dedicated D05 commit created; exact SHA recorded in package metadata.
- Shared persistence integration: M4 ownership
- Shared migrations and DbContext: Not modified

## 2. Implemented Components

### Application
- ILandRevisionRepository
- LandRevisionService
- Land application service registration

### Infrastructure
- LandRevisionRepository
- LandRevisionRecord
- LandRevisionMapper
- LandRevisionRecordConfiguration
- Land infrastructure service registration

### API
- LandEndpointModule
- LandFeatureRegistration
- GET latest land revision endpoint

## 3. Database Mapping Proposal

Table: land_revisions

- Primary key: id
- Project reference: project_id
- Revision sequence: revision_number
- Geometry schema version: geometry_schema_version
- Geometry payload: boundary_geometry_json
- Geometry digest: geometry_hash
- Calculated area: area_m2
- Calculated perimeter: perimeter_m
- Creation timestamp: created_at_utc

Optional reported-area evidence:
- reported_area_original_value
- reported_area_unit
- reported_area_m2
- reported_area_source_file_id
- reported_area_source_page_number
- reported_area_source_reference_text
- reported_area_review_status

Optional location evidence:
- location_locality_id
- location_locality_name
- location_latitude
- location_longitude
- location_source
- location_verification_status
- location_verification_provider
- location_verified_at_utc

## 4. Important Mapping Decisions

### Geometry JSON
- Storage: mediumtext with utf8mb4.
- JSON validity is enforced through JSON_VALID().
- Native MySQL JSON storage was not selected because normalization may change the original JSON text.
- LandRevision computes its SHA-256 digest from the original UTF-8 JSON bytes. Preserving the exact text is necessary for hash verification during rehydration.

### Geometry hash
- Domain representation: sha256: followed by 64 lowercase hexadecimal characters.
- Database representation: varbinary(32).
- Existing PlanGeometryHashConverter is reused.
- No shared converter extraction or Plan behavior change was made.

### Numeric values
- Area and perimeter use CLR double and MySQL double.
- No decimal rounding or arbitrary precision reduction is introduced.

### Enums
- Location source, verification status, reported-area unit and review status use stable string representations.
- Database CHECK constraints restrict supported values.

### Timestamps
- DateTimeOffset is used by the record and mapper.
- Location verification timestamps are normalized to UTC by the domain.

## 5. Constraints and Indexes

- Primary key on id.
- Restrictive foreign key from project_id to projects.
- Unique index on (project_id, revision_number).
- Positive revision number.
- Positive calculated area and perimeter.
- Geometry hash must contain exactly 32 bytes.
- Geometry JSON must be valid.
- Reported-area fields follow all-or-none logical consistency.
- Location fields follow missing/provided and verification consistency rules.

No cascade delete is configured.

## 6. Revision Immutability and Concurrency

- Repository implementation follows append-only revision persistence.
- No update operation is exposed by the Land revision repository.
- The unique index prevents duplicate project/revision-number pairs.
- Current read-latest-then-insert allocation is not an atomic concurrency protocol.
- Concurrent allocation requires an M4-approved protocol.
- No concurrency safety guarantee is claimed.

## 7. Test Evidence

- Infrastructure, Application and API builds succeeded.
- Land mapper tests exist.
- Land EF model tests exist.
- A filtered LandRevisionModelTests execution was attempted.
- Test assembly loading was blocked by local Windows Application Control policy (0x800711C7).
- Zero tests executed in that attempt.
- This is an environment execution limitation, not a confirmed code test failure.
- This earlier test status is superseded by the Final Verification Update below.

## 8. M4 Integration Required

M4 to review and own:

1. Review/approve Land entity discovery in BuildMindDbContext. LandRevisionRecordConfiguration is automatically discovered through the existing ApplyConfigurationsFromAssembly() scan; no explicit DbSet is required.
2. Shared persistence registration.
3. Shared model conventions and compatibility.
4. Migration and model snapshot changes.
5. Migration ordering and schema reconciliation.
6. Approved revision allocation/concurrency protocol.
7. Shared database integration acceptance.

Land feature registration currently requires composition-root integration through AddLandFeature().

M2 has not modified BuildMindDbContext, PersistenceServiceCollectionExtensions, Program.cs, migrations, or the model snapshot. The Land EF configuration is discovered by the existing Infrastructure assembly scan; M4 review remains required.

## 9. JC-01 Dependencies

The following coordinate-frame decisions remain pending joint owner approval:

- Original CRS and source coordinates.
- Projected metric CRS.
- Immutable coordinate-frame identity.
- Projected anchor.
- Transformation provenance.
- Confirmed-land revision binding.
- Versioned digest.
- Stable physical-edge identity.

No premature JC-01 contract finalization is claimed.

## 10. Handoff Status

- Land record and isolated EF configuration: implemented.
- Existing Plan hash converter compatibility: reviewed and reused.
- Land EF configuration is discovered by the existing BuildMindDbContext assembly scan; M4 review/approval and migration/schema integration remain pending.
- Shared persistence registration and AddLandFeature() composition-root wiring: pending M4.
- Shared migrations: pending M4.
- Concurrency protocol: pending M4 decision.
- JC-01: pending joint owner approval.
- Commit: Dedicated D05 commit created; exact SHA recorded in package metadata.
## Final Verification Update ï¿½ 2026-11-25

- Full solution build: PASSED.
- Full solution tests: PASSED.
- Total tests: 2,263.
- Passed: 2,263.
- Failed: 0.
- Skipped: 0.
- Test duration: 111.7 seconds.
- Previously intermittent chunked-body request-limit test: PASSED on isolated rerun and full-suite rerun.
- Earlier Windows Application Control test-loading issue: resolved for the latest test runs.
- No source changes were required for the intermittent test failure.
- Dedicated commit: created. Push and PR: pending.

The latest full solution test run is the authoritative verification result.

