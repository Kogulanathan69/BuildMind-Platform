using System.Text;
using BuildMind.Application.Features.PlanEditor.Integration;
using BuildMind.Infrastructure.Persistence.Records.PlanEditor;
using BuildMind.Infrastructure.Persistence.Repositories.PlanEditor;

namespace BuildMind.Infrastructure.Tests.Persistence;

public sealed class M3ReceiptIdentityGuardTests
{
    [Fact]
    public void Exact_metadata_matches()
    {
        var (scope, identity, receipt) = CreateFixture();

        Assert.Equal(
            M3ReceiptIdentityMatch.MetadataMatches,
            M3ReceiptIdentityGuard.Compare(scope, identity, receipt));
    }

    [Fact]
    public void Different_actor_is_rejected()
    {
        var (scope, identity, _) = CreateFixture();
        var receipt = CreateReceipt(scope, identity, actor: Guid.NewGuid());

        Assert.Equal(
            M3ReceiptIdentityMatch.Mismatch,
            M3ReceiptIdentityGuard.Compare(scope, identity, receipt));
    }

    [Fact]
    public void Different_fingerprint_is_rejected()
    {
        var (scope, identity, _) = CreateFixture();

        var different = CommandFingerprint.Compute(
            Encoding.UTF8.GetBytes("different-command"));

        var receipt = CreateReceipt(
            scope, identity, fingerprint: different.Value);

        Assert.Equal(
            M3ReceiptIdentityMatch.Mismatch,
            M3ReceiptIdentityGuard.Compare(scope, identity, receipt));
    }

    [Fact]
    public void Different_project_is_rejected()
    {
        var (scope, identity, _) = CreateFixture();
        var receipt = CreateReceipt(
            scope, identity, project: Guid.NewGuid());

        Assert.Equal(
            M3ReceiptIdentityMatch.Mismatch,
            M3ReceiptIdentityGuard.Compare(scope, identity, receipt));
    }

    [Fact]
    public void Different_authorization_version_is_rejected()
    {
        var (scope, identity, _) = CreateFixture();
        var receipt = CreateReceipt(
            scope, identity, authorizationVersion: 8);

        Assert.Equal(
            M3ReceiptIdentityMatch.Mismatch,
            M3ReceiptIdentityGuard.Compare(scope, identity, receipt));
    }

    private static (
        AtomicMutationScope Scope,
        MutationIdentity Identity,
        AtomicMutationReceiptRecord Receipt) CreateFixture()
    {
        var scope = AtomicMutationScope.Create(
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            ProvisionalMutationOperation.CandidateCreate,
            Guid.NewGuid(),
            new AuthorizationVersion(7));

        var fingerprint = CommandFingerprint.Compute(
            Encoding.UTF8.GetBytes("candidate-create-test"));

        var identity = new MutationIdentity(
            scope.OperationId,
            scope.Operation,
            MutationFingerprintProfileV1.ProfileNumber,
            fingerprint);

        return (scope, identity, CreateReceipt(scope, identity));
    }

    private static AtomicMutationReceiptRecord CreateReceipt(
        AtomicMutationScope scope,
        MutationIdentity identity,
        Guid? actor = null,
        string? fingerprint = null,
        Guid? project = null,
        long? authorizationVersion = null)
    {
        return new AtomicMutationReceiptRecord
        {
            ProjectId = project ?? scope.ProjectId,
            PlanId = scope.PlanId,
            OperationId = scope.OperationId,
            Operation = scope.Operation,
            FingerprintProfileVersion = identity.FingerprintProfileVersion,
            Fingerprint = fingerprint ?? identity.Fingerprint.Value!,
            AuthenticatedActorId = actor ?? scope.TrustedActorId,
            AuthorizationVersion =
                authorizationVersion ?? scope.AuthorizationVersion.Value,
            DurableOutcomeId = Guid.NewGuid(),
            OutcomePayloadVersion = 1,
            OutcomePayloadJson = "{}",
            RecordedAtUtc = new DateTimeOffset(
                2026, 11, 25, 0, 0, 0, TimeSpan.Zero)
        };
    }
}
