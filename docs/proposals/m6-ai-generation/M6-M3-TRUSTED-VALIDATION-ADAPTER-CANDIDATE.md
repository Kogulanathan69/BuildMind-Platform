# M6 → M3 trusted validation adapter candidate (26 Nov 2026)

**Scope:** isolated, opt-in application adapters for existing M3 interfaces. **NOT an authoritative runtime activation or completed Candidate Create integration.**

## Source files

- `src/BuildMind.Application/Features/PlanEditor/Integration/M6TrustedValidationAdapters.cs`
  - `M6TrustedValidationAdapter` implements existing `ICandidateValidationEvidenceSource` and `IPlanValidationEvidenceVerifier` without modifying M3 shared contracts.
  - `IM6TrustedValidationAuthority` is a **proposed new M6-side port**. Its actual implementation is **not provided**.
  - `M6TrustedValidationAttestation` requires project, plan, candidate, land revision, requirements revision, coordinate frame, land geometry hash, validator identity, rule-set version, provenance and explicit approved freshness and revocation metadata.
- `src/BuildMind.Infrastructure/Integration/M6TrustedValidationServiceCollectionExtensions.cs`
  - Explicit `AddM6TrustedValidationAdapters()` scoped DI method.
  - Refuses registration without exactly one approved authority and TimeProvider; rejects competing provider registrations.
  - **Not called by any API composition root.**
- `tests/BuildMind.Application.ContractTests/Integration/M6TrustedValidationAdapterContractScenarios.cs`
  - Contract-only positive test with a test double plus negative cases; registered in `ProductionAdapterContractScenarios.cs`.
  - A passing test with `FakeAuthority` is **not** evidence of trusted runtime integration.

## Critical interface mismatch and required M3/M4 decision

The existing `ICandidateValidationEvidenceSource.GetAsync(Guid projectId, Guid planId, string exactGeometryHash, CancellationToken)` lacks candidate ID, exact land revision, exact requirements revision, coordinate frame and land hash. `CandidatePreviewService.PreviewAsync` calls it **before candidate persistence**. Therefore resolving candidate ID from a subsequently stored candidate record is not valid. The same hash can occur for multiple candidate identities.

`IM6TrustedValidationAuthority.FindUniqueAsync` MUST return `null` if no unique **server-issued prepared-candidate context** exists, including if ambiguous. It MUST NOT guess a candidate ID from hash. M3/M4 must agree on how that trusted context is provisioned or approve a versioned M3 interface extension. No positive path is safe without this answer.

## Authority and freshness

- `VerifyCurrentlyApplicableAsync` is the authoritative boundary: its future M2/M5/M7/M4-backed implementation must independently re-read current revision bindings, regulatory rule-set authority, provenance and revocation state. It must not trust request flags or client-supplied statuses.
- The adapter requires explicit versioned freshness policy and `FreshUntilUtc`. It deliberately invents no TTL. Existing Python M6 evidence currently has nullable/unapproved freshness fields: therefore current raw Python results will **not** qualify as positive receipts until the owner-approved policy/provider exists.
- The receipt is retrieved by server evidence ID for verification, not accepted from the public DTO. An authenticated, durable backing record must bind the ID to candidate, revisions and precise geometry hash.
- The DTO does not transmit all binding fields; those remain in the independently trusted authority record.
- The verifier must be called before use and again in the mutation transaction by M4 under the approved lock-order and transaction protocol. Remote validation/long-running calls must happen **before** the protected transaction, not inside it.
- Any unapproved/ambiguous/stale/revoked/conflicting status remains `null`, `Unavailable`, or `Rejected`; never `Verified`.

## Existing Python transport: separate pending boundary

`PythonServiceClient.ValidatePlanAsync()` already exists but requires trusted candidate and revision identifiers; it is **not** directly used by this candidate because those are absent from the current M3 source interface. Additionally, `isolated_http.py` requires an internal service token, is unmounted from main application, and `InternalServiceClient` documents authentication as unimplemented. M4/M6 must approve private transport authentication and composition before live adapter wiring. We do **not** silently fall back to unauthenticated calls or synthesize validated output.

## Running tests

After applying this patch on a **separate** `feature/m6-m3-trusted-validation-adapters` branch, with a compatible .NET SDK:

```powershell
# From repository/worktree root
# BuildMind.Application.ContractTests uses its existing Program/Run scenario harness.
dotnet run --project tests/BuildMind.Application.ContractTests -c Release
```

Check the exact solution target framework and installed SDK first. No .NET SDK was available in the artifact creation environment; **C# compilation and test execution are not claimed here**.

## Explicit non-goals / remaining tasks

1. M3/M4 approval of server-issued prepared-candidate context and uniqueness policy (or versioned interface).
2. M4 implementation of trusted persisted receipt repository, transaction-time recheck and approved registration.
3. M2 confirmed land, frame and edge-lineage provider composition.
4. M5 revision-bound readiness/confirmation provider composition.
5. M7 reviewed regulatory rule-set and evidence, plus explicit approved freshness/revocation policy.
6. M6 private Python validation service authentication, resolver, real runtime composition and cross-language tests.
7. DI registration only after those approvals and provider registrations. No endpoint, migration, protected merge or production activation in this patch.

**Readiness: CONTRACT CANDIDATE ONLY.** Independent development GO; authoritative runtime acceptance PENDING; production NO-GO.
