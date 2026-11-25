using BuildMind.Application.Features.PlanEditor.Integration;
using BuildMind.Infrastructure.Persistence.Records.PlanEditor;

namespace BuildMind.Infrastructure.Persistence.Repositories.PlanEditor;

internal enum M3ReceiptIdentityMatch
{
    MetadataMatches,
    Mismatch
}

/// <summary>
/// Persistence-local expectation; the caller must establish trusted scope and
/// validate the application contract before constructing this metadata.
/// </summary>
internal sealed record M3ReceiptExpectation(
    Guid ProjectId,
    Guid PlanId,
    Guid OperationId,
    AtomicReceiptOperation Operation,
    Guid ActorId,
    long AuthorizationVersion,
    int FingerprintProfileVersion,
    CommandFingerprint Fingerprint);

/// <summary>
/// Checks historical receipt metadata only.
/// A match is NOT authorization, replay approval, or verified outcome evidence.
/// </summary>
internal static class M3ReceiptIdentityGuard
{
    internal static M3ReceiptIdentityMatch Compare(
        M3ReceiptExpectation expected,
        Guid mutationOperationId,
        AtomicReceiptOperation mutationOperation,
        AtomicMutationReceiptRecord receipt)
    {
        ArgumentNullException.ThrowIfNull(expected);
        ArgumentNullException.ThrowIfNull(receipt);

        if (expected.ProjectId == Guid.Empty ||
            expected.PlanId == Guid.Empty ||
            expected.OperationId == Guid.Empty ||
            expected.ActorId == Guid.Empty ||
            expected.AuthorizationVersion <= 0 ||
            !Enum.IsDefined(expected.Operation) ||
            mutationOperationId != expected.OperationId ||
            mutationOperation != expected.Operation ||
            expected.FingerprintProfileVersion != MutationFingerprintProfileV1.ProfileNumber ||
            !expected.Fingerprint.IsValid ||
            receipt.ProjectId != expected.ProjectId ||
            receipt.PlanId != expected.PlanId ||
            receipt.OperationId != expected.OperationId ||
            receipt.Operation != expected.Operation ||
            receipt.AuthenticatedActorId != expected.ActorId ||
            receipt.AuthorizationVersion != expected.AuthorizationVersion ||
            receipt.FingerprintProfileVersion != expected.FingerprintProfileVersion ||
            !string.Equals(receipt.Fingerprint, expected.Fingerprint.Value, StringComparison.Ordinal))
        {
            return M3ReceiptIdentityMatch.Mismatch;
        }

        return M3ReceiptIdentityMatch.MetadataMatches;
    }
}
