using BuildMind.Application.Features.PlanEditor.Integration;
using BuildMind.Application.Features.PlanEditor.Versioning;
using BuildMind.Application.Features.PlanEditor.Contracts;

namespace BuildMind.Application.ContractTests.Integration;

/// <summary>Contract-only tests; FakeAuthority is NOT an authoritative runtime implementation.</summary>
internal static class M6TrustedValidationAdapterContractScenarios
{
    private const string Hash = "sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private const string LandHash = "sha256:bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
    private static readonly DateTimeOffset Now = new(2026, 11, 26, 12, 0, 0, TimeSpan.Zero);

    public static void Register(Action<string, Action> run)
    {
        run("M6 adapter accepts only a fresh, independently verified trusted attestation", () =>
        {
            var record = Record();
            var authority = new FakeAuthority(record);
            var adapter = new M6TrustedValidationAdapter(authority, new FixedClock());
            var reference = adapter.GetAsync(record.ProjectId, record.PlanId, Hash, default)
                .GetAwaiter().GetResult();
            Check(reference is not null && reference.ValidationId == record.ValidationId,
                "Trusted evidence was not returned by the test authority.");
            Check(adapter.VerifyAsync(record.ProjectId, record.PlanId, reference!, Hash, default)
                    .GetAwaiter().GetResult() == ValidationEvidenceStatus.Verified,
                "Exact reference was not verified by the test authority.");
            Check(authority.CurrentChecks == 2, "Both source and verifier must recheck current authority.");
        });

        run("M6 adapter refuses missing or ambiguous evidence and invalid identity", () =>
        {
            var record = Record();
            var authority = new FakeAuthority(null);
            var adapter = new M6TrustedValidationAdapter(authority, new FixedClock());
            Check(adapter.GetAsync(record.ProjectId, record.PlanId, Hash, default)
                .GetAwaiter().GetResult() is null, "Missing or ambiguous evidence was accepted.");
            Check(adapter.GetAsync(Guid.Empty, record.PlanId, Hash, default)
                .GetAwaiter().GetResult() is null, "Empty project ID was accepted.");
            Check(adapter.GetAsync(record.ProjectId, record.PlanId, "sha256:BAD", default)
                .GetAwaiter().GetResult() is null, "Invalid hash was accepted.");
            Check(authority.CurrentChecks == 0, "Unresolved evidence reached verification.");
        });

        run("M6 adapter rejects stale revoked and contradictory attestations", () =>
        {
            var record = Record();
            foreach (var invalid in new[]
            {
                record with { Revoked = true },
                record with { FreshUntilUtc = Now },
                record with { FreshUntilUtc = null },
                record with { FreshnessPolicyVersion = null! },
                record with { ProjectId = Guid.NewGuid() },
                record with { CandidateId = Guid.Empty },
                record with { RequirementsRevisionId = Guid.Empty },
                record with { GeometryHash = LandHash },
                record with { CoordinateFrameId = "" },
                record with { GeometryValid = false },
                record with { RequirementsMatch = null },
                record with { RegulatoryEvidenceStatus = "UNVERIFIED" },
                record with { RuleSetVersion = null },
                record with { HasBlockingIssues = true },
                record with { Provenance = "CLIENT_CLAIM" },
                record with { ValidatorVersion = "unknown" }
            })
            {
                var adapter = new M6TrustedValidationAdapter(new FakeAuthority(invalid), new FixedClock());
                Check(adapter.GetAsync(record.ProjectId, record.PlanId, Hash, default)
                    .GetAwaiter().GetResult() is null, "Invalid attestation was accepted.");
            }
        });

        run("M6 adapter rejects changed client references and mismatched geometry", () =>
        {
            var record = Record();
            var adapter = new M6TrustedValidationAdapter(new FakeAuthority(record), new FixedClock());
            var reference = adapter.GetAsync(record.ProjectId, record.PlanId, Hash, default)
                .GetAwaiter().GetResult()!;
            Check(adapter.VerifyAsync(record.ProjectId, record.PlanId,
                    new PlanValidationReferenceDto
                    {
                        ValidationId = reference.ValidationId,
                        ValidatorVersion = reference.ValidatorVersion,
                        GeometryHash = reference.GeometryHash,
                        GeometryValid = reference.GeometryValid,
                        RequirementsMatch = false,
                        RegulatoryEvidenceStatus = reference.RegulatoryEvidenceStatus,
                        HasBlockingIssues = reference.HasBlockingIssues,
                        ValidatedAtUtc = reference.ValidatedAtUtc
                    }, Hash, default).GetAwaiter().GetResult() == ValidationEvidenceStatus.Rejected,
                "A changed client reference was accepted.");
            Check(adapter.VerifyAsync(record.ProjectId, record.PlanId, reference, LandHash, default)
                .GetAwaiter().GetResult() == ValidationEvidenceStatus.Rejected,
                "A mismatched geometry hash was accepted.");
            Check(adapter.VerifyAsync(record.ProjectId, Guid.NewGuid(), reference, Hash, default)
                .GetAwaiter().GetResult() == ValidationEvidenceStatus.Rejected,
                "A different plan ID was accepted.");
        });

        run("M6 adapter returns unavailable for missing receipt or current authority", () =>
        {
            var record = Record();
            var reference = new M6TrustedValidationAdapter(new FakeAuthority(record), new FixedClock())
                .GetAsync(record.ProjectId, record.PlanId, Hash, default).GetAwaiter().GetResult()!;
            var missing = new M6TrustedValidationAdapter(new FakeAuthority(null), new FixedClock());
            Check(missing.VerifyAsync(record.ProjectId, record.PlanId, reference, Hash, default)
                .GetAwaiter().GetResult() == ValidationEvidenceStatus.Unavailable,
                "Unavailable receipt was accepted.");
            var unavailable = new M6TrustedValidationAdapter(
                new FakeAuthority(record, M6AuthoritativeEvidenceDecision.Unavailable), new FixedClock());
            Check(unavailable.GetAsync(record.ProjectId, record.PlanId, Hash, default)
                .GetAwaiter().GetResult() is null, "Unavailable authority returned positive evidence.");
            Check(unavailable.VerifyAsync(record.ProjectId, record.PlanId, reference, Hash, default)
                .GetAwaiter().GetResult() == ValidationEvidenceStatus.Unavailable,
                "Unavailable authority returned Verified.");
            var revoked = new M6TrustedValidationAdapter(
                new FakeAuthority(record, M6AuthoritativeEvidenceDecision.Rejected), new FixedClock());
            Check(revoked.VerifyAsync(record.ProjectId, record.PlanId, reference, Hash, default)
                .GetAwaiter().GetResult() == ValidationEvidenceStatus.Rejected,
                "Rejected current revision returned Verified.");
        });

        run("M6 adapter propagates caller cancellation before trust lookup", () =>
        {
            var record = Record();
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            var adapter = new M6TrustedValidationAdapter(new FakeAuthority(record), new FixedClock());
            try
            {
                adapter.GetAsync(record.ProjectId, record.PlanId, Hash, cancellation.Token)
                    .GetAwaiter().GetResult();
                throw new InvalidOperationException("Cancellation was ignored.");
            }
            catch (OperationCanceledException) { }
        });
    }

    private static M6TrustedValidationAttestation Record() => new(
        Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
        Guid.NewGuid(), Guid.NewGuid(), Hash, LandHash, "approved-projected-frame",
        "m6-plan-geometry/1", "SERVER_RESOLVED_EXACT_UTF8_GEOMETRY",
        true, true, "REVIEWED", "reviewed-ruleset", false,
        Now.AddMinutes(-1), "approved-policy-test-fixture", Now.AddMinutes(1), false);

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class FakeAuthority(
        M6TrustedValidationAttestation? attestation,
        M6AuthoritativeEvidenceDecision decision = M6AuthoritativeEvidenceDecision.Verified)
        : IM6TrustedValidationAuthority
    {
        public int CurrentChecks { get; private set; }

        public Task<M6TrustedValidationAttestation?> FindUniqueAsync(
            Guid projectId, Guid planId, string exactGeometryHash, CancellationToken token) =>
            Task.FromResult(attestation);

        public Task<M6TrustedValidationAttestation?> FindByValidationIdAsync(
            Guid projectId, Guid planId, Guid validationId, CancellationToken token) =>
            Task.FromResult(attestation);

        public Task<M6AuthoritativeEvidenceDecision> VerifyCurrentlyApplicableAsync(
            M6TrustedValidationAttestation record, CancellationToken token)
        {
            CurrentChecks++;
            return Task.FromResult(decision);
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
