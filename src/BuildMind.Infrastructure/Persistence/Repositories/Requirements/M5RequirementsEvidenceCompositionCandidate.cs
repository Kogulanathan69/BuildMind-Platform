using BuildMind.Application.Features.PlanEditor.Integration;
using BuildMind.Infrastructure.Persistence;

namespace BuildMind.Infrastructure.Persistence.Repositories.Requirements;

internal enum M5EvidenceCompositionStatus
{
    Denied,
    Missing,
    Stale,
    BindingMismatch,
    InputsMatch
}

/// <summary>
/// Isolated M5/M3 composition candidate.
///
/// A matching binding proves only that the supplied inputs match
/// the applicable persisted requirements snapshot.
///
/// The trusted caller must establish actor/session authority,
/// approved catalogue and geometry inputs, and retain the
/// caller-owned transaction through the consuming mutation.
///
/// Customer confirmation, readiness and validator provenance
/// must be independently established. No production DI.
/// </summary>
internal sealed class M5RequirementsEvidenceCompositionCandidate(
    BuildMindDbContext context)
{
    internal async Task<M5EvidenceCompositionStatus> VerifyAsync(
        ProjectAuthorizationSnapshot scope,
        Guid expectedRevisionId,
        Guid planId,
        Guid candidateId,
        string catalogueIdentity,
        string catalogueVersion,
        string geometrySha256,
        M5RequirementsEvidenceBindingCandidate? claimed,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        ArgumentNullException.ThrowIfNull(scope);

        var applicable =
            await new M5ApplicableRequirementsCandidate(context)
                .VerifyAsync(
                    scope,
                    expectedRevisionId,
                    cancellationToken);

        switch (applicable.Status)
        {
            case M5ApplicableRequirementsStatus.Denied:
                return M5EvidenceCompositionStatus.Denied;

            case M5ApplicableRequirementsStatus.Missing:
                return M5EvidenceCompositionStatus.Missing;

            case M5ApplicableRequirementsStatus.Stale:
                return M5EvidenceCompositionStatus.Stale;

            case M5ApplicableRequirementsStatus.Current:
                break;

            default:
                throw new InvalidDataException(
                    "Unexpected applicability status.");
        }

        var snapshot = applicable.Snapshot
            ?? throw new InvalidDataException(
                "Applicable snapshot is missing.");

        cancellationToken.ThrowIfCancellationRequested();

        var expected = M5RequirementsEvidenceBinding.Capture(
            snapshot,
            scope.ProjectId,
            planId,
            candidateId,
            scope.Version.Value,
            catalogueIdentity,
            catalogueVersion,
            geometrySha256);

        return M5RequirementsEvidenceBinding.MatchesInputs(
            expected, claimed)
            ? M5EvidenceCompositionStatus.InputsMatch
            : M5EvidenceCompositionStatus.BindingMismatch;
    }
}