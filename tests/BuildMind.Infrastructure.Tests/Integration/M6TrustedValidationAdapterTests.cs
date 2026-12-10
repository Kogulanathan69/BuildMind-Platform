using BuildMind.Application.Features.PlanEditor.Contracts;
using BuildMind.Application.Features.PlanEditor.Editing;
using BuildMind.Application.Features.PlanEditor.Integration;
using BuildMind.Application.Features.PlanEditor.Versioning;
using BuildMind.Infrastructure.Integration;
using Microsoft.Extensions.DependencyInjection;

namespace BuildMind.Infrastructure.Tests.Integration;

/// <summary>Adapter unit tests; FakeAuthority is NOT an authoritative runtime implementation.</summary>
public sealed class M6TrustedValidationAdapterTests
{
    private const string Hash = "sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private const string LandHash = "sha256:bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
    private static readonly DateTimeOffset Now = new(2026, 11, 26, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task M6_adapter_accepts_only_a_fresh_independently_verified_trusted_attestation()
    {
        var record = Record();
        var authority = new FakeAuthority(record);
        var adapter = new M6TrustedValidationAdapter(authority, new FixedClock());

        var reference = await adapter.GetAsync(record.ProjectId, record.PlanId, Hash, default);
        Assert.NotNull(reference);
        Assert.Equal(record.ValidationId, reference!.ValidationId);
        Assert.Equal(ValidationEvidenceStatus.Verified,
            await adapter.VerifyAsync(record.ProjectId, record.PlanId, reference, Hash, default));
        Assert.Equal(2, authority.CurrentChecks);
    }

    [Fact]
    public async Task M6_adapter_refuses_missing_or_ambiguous_evidence_and_invalid_identity()
    {
        var record = Record();
        var authority = new FakeAuthority(null);
        var adapter = new M6TrustedValidationAdapter(authority, new FixedClock());

        Assert.Null(await adapter.GetAsync(record.ProjectId, record.PlanId, Hash, default));
        Assert.Null(await adapter.GetAsync(Guid.Empty, record.PlanId, Hash, default));
        Assert.Null(await adapter.GetAsync(record.ProjectId, record.PlanId, "sha256:BAD", default));
        Assert.Equal(0, authority.CurrentChecks);
    }

    [Fact]
    public async Task M6_adapter_rejects_stale_revoked_and_contradictory_attestations()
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
            Assert.Null(await adapter.GetAsync(record.ProjectId, record.PlanId, Hash, default));
        }
    }

    [Fact]
    public async Task M6_adapter_rejects_changed_client_references_and_mismatched_geometry()
    {
        var record = Record();
        var adapter = new M6TrustedValidationAdapter(new FakeAuthority(record), new FixedClock());
        var reference = await adapter.GetAsync(record.ProjectId, record.PlanId, Hash, default);
        Assert.NotNull(reference);

        Assert.Equal(ValidationEvidenceStatus.Rejected, await adapter.VerifyAsync(record.ProjectId, record.PlanId,
            new PlanValidationReferenceDto
            {
                ValidationId = reference!.ValidationId,
                ValidatorVersion = reference.ValidatorVersion,
                GeometryHash = reference.GeometryHash,
                GeometryValid = reference.GeometryValid,
                RequirementsMatch = false,
                RegulatoryEvidenceStatus = reference.RegulatoryEvidenceStatus,
                HasBlockingIssues = reference.HasBlockingIssues,
                ValidatedAtUtc = reference.ValidatedAtUtc
            }, Hash, default));
        Assert.Equal(ValidationEvidenceStatus.Rejected,
            await adapter.VerifyAsync(record.ProjectId, record.PlanId, reference, LandHash, default));
        Assert.Equal(ValidationEvidenceStatus.Rejected,
            await adapter.VerifyAsync(record.ProjectId, Guid.NewGuid(), reference, Hash, default));
    }

    [Fact]
    public async Task M6_adapter_returns_unavailable_for_missing_receipt_or_current_authority()
    {
        var record = Record();
        var reference = await new M6TrustedValidationAdapter(new FakeAuthority(record), new FixedClock())
            .GetAsync(record.ProjectId, record.PlanId, Hash, default);
        Assert.NotNull(reference);

        var missing = new M6TrustedValidationAdapter(new FakeAuthority(null), new FixedClock());
        Assert.Equal(ValidationEvidenceStatus.Unavailable,
            await missing.VerifyAsync(record.ProjectId, record.PlanId, reference!, Hash, default));

        var unavailable = new M6TrustedValidationAdapter(
            new FakeAuthority(record, M6AuthoritativeEvidenceDecision.Unavailable), new FixedClock());
        Assert.Null(await unavailable.GetAsync(record.ProjectId, record.PlanId, Hash, default));
        Assert.Equal(ValidationEvidenceStatus.Unavailable,
            await unavailable.VerifyAsync(record.ProjectId, record.PlanId, reference!, Hash, default));

        var revoked = new M6TrustedValidationAdapter(
            new FakeAuthority(record, M6AuthoritativeEvidenceDecision.Rejected), new FixedClock());
        Assert.Equal(ValidationEvidenceStatus.Rejected,
            await revoked.VerifyAsync(record.ProjectId, record.PlanId, reference!, Hash, default));
    }

    [Fact]
    public async Task M6_adapter_propagates_caller_cancellation_before_trust_lookup()
    {
        var record = Record();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var adapter = new M6TrustedValidationAdapter(new FakeAuthority(record), new FixedClock());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => adapter.GetAsync(record.ProjectId, record.PlanId, Hash, cancellation.Token));
    }

    [Fact]
    public void AddM6TrustedValidationAdapters_registers_both_ports_when_authority_and_clock_exist()
    {
        var services = new ServiceCollection();
        services.AddSingleton<TimeProvider>(new FixedClock());
        services.AddSingleton<IM6TrustedValidationAuthority>(new FakeAuthority(Record()));
        services.AddM6TrustedValidationAdapters();

        using var provider = services.BuildServiceProvider();
        var source = provider.GetRequiredService<ICandidateValidationEvidenceSource>();
        var verifier = provider.GetRequiredService<IPlanValidationEvidenceVerifier>();
        Assert.Same(source, verifier);
        Assert.IsType<M6TrustedValidationAdapter>(source);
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
}
