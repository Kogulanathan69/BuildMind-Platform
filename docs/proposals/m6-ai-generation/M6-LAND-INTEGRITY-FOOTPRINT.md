# M6 Land Integrity and Explicit Footprint

## Scope

STEP 56B-33B-02 and STEP 56B-33B-03.

Baseline: PR #116 merged into develop.

## Implemented

- Exact UTF-8 land payload SHA-256 verification.
- Strict digest syntax and payload size policy.
- Malformed UTF-8 and hash mismatch rejection.
- Edge-lineage numeric overflow protection.
- Explicit room and wall polygon union.
- Coordinate-frame consistency checks.
- Invalid and disconnected polygon rejection.
- Wall boundary-crossing regression coverage.

## Implementation

- python-services/app/geometry/land_integrity.py
- python-services/app/geometry/exterior_footprint.py
- python-services/app/geometry/edge_lineage.py

## Verified local regression

- Focused Python: 86 passed.
- Full Python: 1064 passed.
- Additional tests over PR #116 baseline: 50.
- Failed tests: 0.
- Existing Starlette deprecation warning: 1.

## Trust boundaries and limitations

The byte integrity helper requires a trusted expected digest.
Matching a digest does not establish geometry validity,
ownership, revision authority or land confirmation.

The footprint helper accepts explicit occupied room and wall
polygons. It does not derive wall thickness from centrelines,
verify component completeness, or establish regulatory compliance.

The digest syntax used by the isolated helper is not a declaration
of the final M2 shared land hash contract.

Disconnected footprints are rejected, not silently repaired.
A successful union does not establish authoritative containment.

## Outstanding integration

- M2 authoritative land revision and digest binding.
- Approved CRS, origin and coordinate-frame metadata.
- Authoritative wall polygon derivation and completeness.
- Stable source-edge identity binding.
- M5 requirements and M7 regulatory evidence.
- M1/M4 Candidate Reject atomic integration.
- Shared-wall topology and opening remapping.
- Cross-member end-to-end regression.

## Activation status

Isolated implementation only.

No new production DI registration.
No endpoint activation.
No database migration or mutation.
No protected-branch merge.

Integration readiness: PARTIAL.
Production activation: NO-GO.
