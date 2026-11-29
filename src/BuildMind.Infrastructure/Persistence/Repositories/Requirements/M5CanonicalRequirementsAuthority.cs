using BuildMind.Application.Abstractions;
using BuildMind.Application.Features.PlanEditor.Integration;
using BuildMind.Application.Features.Requirements.Integration;
using BuildMind.Domain.Entities;
using BuildMind.Infrastructure.Persistence;
using BuildMind.Infrastructure.Persistence.Repositories.Projects;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using System.Data;

namespace BuildMind.Infrastructure.Persistence.Repositories.Requirements;

internal sealed class M5CanonicalRequirementsAuthority(BuildMindDbContext expectedContext,
    ICurrentUser user, IM5PersistedAuthorityDependenciesCandidate dependencies) : IM5JointRequirementsAuthorityCandidate
{
    public async Task<M5AuthorityObservation?> ReadAsync(BuildMindDbContext context, ProjectAuthorizationSnapshot scope,
        M5AuthorityRequest request, CancellationToken token)
    {
        if (!ReferenceEquals(context, expectedContext)) throw new InvalidOperationException("Context mismatch.");
        var tx = context.Database.CurrentTransaction ?? throw new InvalidOperationException("Caller transaction required.");
        if (!await M5CanonicalSecurity.LockAsync(context, user, scope, token)) return null;
        var confirmation = await new M5CanonicalConfirmationRepository(context, user).ReadAsync(scope, user.GetRequiredSessionVersion(), request.RequirementsRevisionId, token);
        if (confirmation.Status is not (M5ConfirmationStatus.Confirmed or M5ConfirmationStatus.Missing)) return null;
        var current = await new M5ApplicableRequirementsCandidate(context).VerifyAsync(scope, request.RequirementsRevisionId, token);
        if (current.Status != M5ApplicableRequirementsStatus.Current || current.Snapshot is null) return null;
        var observation = await dependencies.ReadAsync(context, scope, request, current.Snapshot, confirmation.Observation, token);
        if (!ReferenceEquals(tx, context.Database.CurrentTransaction)) throw new InvalidOperationException("Authority changed transaction.");
        if (observation?.ReadinessContext is null || observation.AuthorizationVersion != scope.Version.Value) return null;
        var readiness = observation.ReadinessContext;
        if (readiness.ProjectId != scope.ProjectId || readiness.AuthenticatedUserId != scope.ActorId ||
            readiness.CurrentRequirements is null || M5RequirementsEvidenceBinding.ComputeSnapshotDigest(readiness.CurrentRequirements) !=
                M5RequirementsEvidenceBinding.ComputeSnapshotDigest(current.Snapshot)) return null;
        // External confirmation observations are never used as proof. Readiness service in the gate validates the remaining dependencies.
        return observation with { Confirmation = confirmation.Observation, ReadinessContext = readiness with { CurrentRequirements = current.Snapshot } };
    }
}

// Historical and current reads are distinguished; caller retains the same transaction through M3 mutation.
internal sealed class M5CanonicalRequirementsReader(BuildMindDbContext context, ICurrentUser user)
{
    internal async Task<M5ApplicableRequirementsResult> GetCurrentAsync(ProjectAuthorizationSnapshot scope, CancellationToken ct)
    {
        if (!await M5CanonicalSecurity.LockAsync(context,user,scope,ct)) return new(M5ApplicableRequirementsStatus.Denied);
        return await new M5RequirementsRevisionProviderCandidate(context).GetCurrentAsync(scope,ct);
    }
    internal async Task<M5ExactRequirementsResult> GetExactAsync(ProjectAuthorizationSnapshot scope, Guid revisionId, CancellationToken ct)
    {
        if (!await M5CanonicalSecurity.LockAsync(context,user,scope,ct)) return new(M5ExactRequirementsStatus.Denied);
        return await new M5RequirementsRevisionProviderCandidate(context).GetExactAsync(scope,revisionId,ct);
    }
}
