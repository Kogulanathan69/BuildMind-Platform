using BuildMind.Application.Features.PlanEditor.Integration;
using BuildMind.Infrastructure.Persistence;
using BuildMind.Infrastructure.Persistence.Repositories.Requirements;
using Microsoft.EntityFrameworkCore;

namespace BuildMind.Persistence.IntegrationTests;

/// <summary>
/// Test-assembly-only executable M5 Candidate Create binding proposal. Not a production adapter.
/// Promotion requires explicit M3/M4/Captain F02 scope approval. The caller must establish
/// trusted actor/session authority and the approved M4 transaction/locks first.
/// An AuthorityChecksMatch result is only requirements-side compatibility, not permission
/// to create a candidate, write a receipt, or activate an endpoint.
/// </summary>
internal sealed class M5PreparedCandidateRequirementsBindingCandidate(
    BuildMindDbContext context, IM5JointRequirementsAuthorityCandidate authority, TimeProvider clock)
{
    internal async Task<M5JointAuthorityResult> VerifyAsync(
        CandidateCreateMutationRequest request, PreparedCandidateSnapshot prepared,
        string catalogueIdentity, string catalogueVersion, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(prepared);
        var transaction = context.Database.CurrentTransaction ??
            throw new InvalidOperationException("Caller-owned transaction required.");
        var scope = request.Scope;
        if (scope.Operation != ProvisionalMutationOperation.CandidateCreate ||
            prepared.OwnerId != scope.TrustedActorId ||
            prepared.Geometry.ProjectId != scope.ProjectId || prepared.Geometry.PlanId != scope.PlanId ||
            prepared.BaseRevisionId != request.ExpectedBaseRevisionId ||
            prepared.LandRevisionId != request.LandRevisionId ||
            prepared.RequirementsRevisionId != request.RequirementsRevisionId)
            return new(M5JointAuthorityStatus.BindingMismatch);

        // FrozenGeometrySnapshot already validates the exact bytes and canonical sha256: digest.
        // M5 binding uses the raw 64 hex characters; no JSON reserialization is performed.
        var hash = prepared.Geometry.GeometryHash;
        if (hash.Length != 71 || !hash.StartsWith("sha256:", StringComparison.Ordinal))
            return new(M5JointAuthorityStatus.BindingMismatch);
        var input = new M5AuthorityRequest(scope.OperationId, M5ConsumingOperation.CandidateCreate,
            request.RequirementsRevisionId, scope.PlanId, prepared.CandidateId, request.LandRevisionId,
            catalogueIdentity, catalogueVersion, hash[7..].ToUpperInvariant());
        var result = await new M5JointRequirementsAuthorityCandidate(context, authority, clock)
            .VerifyAsync(new ProjectAuthorizationSnapshot(scope.ProjectId, scope.TrustedActorId,
                scope.AuthorizationVersion), input, token);
        if (!ReferenceEquals(transaction, context.Database.CurrentTransaction))
            throw new InvalidOperationException("Requirements authority changed transaction.");
        if (result.Status != M5JointAuthorityStatus.AuthorityChecksMatch) return result;
        // Strict same-validation-ID proposal; different evidence identities need an approved
        // explicit linkage contract, not a guessed equivalence between M5 and M6 evidence.
        if (result.Snapshot?.RequirementsRevisionId != request.RequirementsRevisionId ||
            result.Snapshot?.LandRevisionId != request.LandRevisionId ||
            result.ValidationId != prepared.Validation.ValidationId)
            return new(M5JointAuthorityStatus.BindingMismatch);
        return result;
    }
}