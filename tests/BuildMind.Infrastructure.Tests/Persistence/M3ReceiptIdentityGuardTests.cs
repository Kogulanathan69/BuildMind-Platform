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
            Compare(scope, identity, receipt));
    }

    [Fact]
    public void Different_actor_is_rejected()
    {
        var (scope, identity, _) = CreateFixture();
        var receipt = CreateReceipt(scope, identity, actor: Guid.NewGuid());

        Assert.Equal(
            M3ReceiptIdentityMatch.Mismatch,
            Compare(scope, identity, receipt));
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
            Compare(scope, identity, receipt));
    }

    [Fact]
    public void Different_project_is_rejected()
    {
        var (scope, identity, _) = CreateFixture();
        var receipt = CreateReceipt(
            scope, identity, project: Guid.NewGuid());

        Assert.Equal(
            M3ReceiptIdentityMatch.Mismatch,
            Compare(scope, identity, receipt));
    }

    [Fact]
    public void Different_authorization_version_is_rejected()
    {
        var (scope, identity, _) = CreateFixture();
        var receipt = CreateReceipt(
            scope, identity, authorizationVersion: 8);

        Assert.Equal(
            M3ReceiptIdentityMatch.Mismatch,
            Compare(scope, identity, receipt));
    }

    [Fact]
    public void Different_persisted_operation_is_rejected()
    {
        var (scope, identity, _) = CreateFixture();
        var receipt = CreateReceipt(scope, identity, operation: AtomicReceiptOperation.CandidateApply);
        Assert.Equal(M3ReceiptIdentityMatch.Mismatch, Compare(scope, identity, receipt));
    }

    [Fact]
    public void Undefined_persisted_operation_is_rejected()
    {
        var (scope, identity, _) = CreateFixture();
        var receipt = CreateReceipt(scope, identity, operation: (AtomicReceiptOperation)999);
        Assert.Equal(M3ReceiptIdentityMatch.Mismatch, Compare(scope, identity, receipt));
    }

    [Fact]
    public void Different_mutation_operation_id_is_rejected()
    {
        var (scope, identity, receipt) = CreateFixture();
        Assert.Equal(M3ReceiptIdentityMatch.Mismatch, M3ReceiptIdentityGuard.Compare(
            Expect(scope, identity), Guid.NewGuid(), ToReceiptOperation(identity.Operation), receipt));
    }

    private static M3ReceiptIdentityMatch Compare(
        AtomicMutationScope scope, MutationIdentity identity, AtomicMutationReceiptRecord receipt) =>
        M3ReceiptIdentityGuard.Compare(
            Expect(scope, identity), identity.OperationId, ToReceiptOperation(identity.Operation), receipt);

    private static M3ReceiptExpectation Expect(AtomicMutationScope scope, MutationIdentity identity) =>
        new(scope.ProjectId, scope.PlanId, scope.OperationId, ToReceiptOperation(scope.Operation),
            scope.TrustedActorId, scope.AuthorizationVersion.Value,
            identity.FingerprintProfileVersion, identity.Fingerprint);

    private static AtomicReceiptOperation ToReceiptOperation(ProvisionalMutationOperation operation) =>
        operation switch
        {
            ProvisionalMutationOperation.CandidateCreate => AtomicReceiptOperation.CandidateCreate,
            ProvisionalMutationOperation.CandidateApply => AtomicReceiptOperation.CandidateApply,
            ProvisionalMutationOperation.CandidateReject => AtomicReceiptOperation.CandidateReject,
            ProvisionalMutationOperation.CandidateExpire => AtomicReceiptOperation.CandidateExpire,
            ProvisionalMutationOperation.PlanRevisionAppend => AtomicReceiptOperation.PlanRevisionAppend,
            ProvisionalMutationOperation.FinalPlanConfirmation => AtomicReceiptOperation.FinalPlanConfirmation,
            _ => throw new ArgumentOutOfRangeException(nameof(operation))
        };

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
        long? authorizationVersion = null,
        AtomicReceiptOperation? operation = null)
    {
        return new AtomicMutationReceiptRecord
        {
            ProjectId = project ?? scope.ProjectId,
            PlanId = scope.PlanId,
            OperationId = scope.OperationId,
            Operation = operation ?? ToReceiptOperation(scope.Operation),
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
