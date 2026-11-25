using BuildMind.Application.Features.PlanEditor.Integration;
using BuildMind.Infrastructure.Persistence.Records.PlanEditor;

namespace BuildMind.Infrastructure.Persistence.Repositories.PlanEditor;

internal enum M3ReceiptIdentityMatch
{
    MetadataMatches,
    Mismatch
}

/// <summary>
/// Checks historical receipt metadata only.
/// A match is NOT authorization, replay approval, or verified outcome evidence.
/// </summary>
internal static class M3ReceiptIdentityGuard
{
    internal static M3ReceiptIdentityMatch Compare(
        AtomicMutationScope scope,
        MutationIdentity mutation,
        AtomicMutationReceiptRecord receipt)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(mutation);
        ArgumentNullException.ThrowIfNull(receipt);

        if (mutation.OperationId != scope.OperationId ||
            mutation.Operation != scope.Operation ||
            mutation.FingerprintProfileVersion !=
                MutationFingerprintProfileV1.ProfileNumber ||
            !mutation.Fingerprint.IsValid ||
            receipt.ProjectId != scope.ProjectId ||
            receipt.PlanId != scope.PlanId ||
            receipt.OperationId != scope.OperationId ||
            receipt.Operation != scope.Operation ||
            receipt.AuthenticatedActorId != scope.TrustedActorId ||
            receipt.AuthorizationVersion != scope.AuthorizationVersion.Value ||
            receipt.FingerprintProfileVersion != mutation.FingerprintProfileVersion ||
            !string.Equals(
                receipt.Fingerprint,
                mutation.Fingerprint.Value,
                StringComparison.Ordinal))
        {
            return M3ReceiptIdentityMatch.Mismatch;
        }

        return M3ReceiptIdentityMatch.MetadataMatches;
    }
}
