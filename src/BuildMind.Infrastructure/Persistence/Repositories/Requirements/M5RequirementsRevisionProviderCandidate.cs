using System.Data;
using BuildMind.Application.Features.PlanEditor.Integration;
using BuildMind.Domain.Entities;
using BuildMind.Infrastructure.Persistence.Mapping;
using BuildMind.Infrastructure.Persistence.Records;
using BuildMind.Infrastructure.Persistence.Repositories.Projects;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace BuildMind.Infrastructure.Persistence.Repositories.Requirements;

internal enum M5ExactRequirementsStatus { Denied, Missing, Found }
internal sealed record M5ExactRequirementsResult(M5ExactRequirementsStatus Status, RequirementRevision? Snapshot = null);

/// <summary>
/// Transaction-scoped requirements provider candidate for M3/M4 composition. The caller must establish
/// trusted M1 account/session authority and preceding locks, then retain this same ReadCommitted
/// transaction through the consuming mutation. Current and historical retrieval are distinct.
/// Neither a saved revision nor a successful lookup certifies confirmation, readiness or catalogue approval.
/// No public API or DI activation is implied.
/// </summary>
internal sealed class M5RequirementsRevisionProviderCandidate(BuildMindDbContext context)
{
    internal async Task<M5ApplicableRequirementsResult> GetCurrentAsync(
        ProjectAuthorizationSnapshot scope, CancellationToken cancellationToken)
    {
        if (!await AuthorizeAsync(scope, cancellationToken))
            return new(M5ApplicableRequirementsStatus.Denied);

        // Same existing head row and project-before-head protocol as M3LockedRequirementsHeadGuard.
        // Missing heads fail closed; no gap-lock guarantee is assumed.
        var rows = await context.Database.SqlQuery<LockedHead>($"""
            SELECT current_revision_id AS CurrentRevisionId,
                   current_revision_number AS CurrentRevisionNumber
            FROM project_requirement_heads
            WHERE project_id = {scope.ProjectId}
            FOR UPDATE
            """).ToListAsync(cancellationToken);
        var head = rows.SingleOrDefault();
        if (head is null) return new(M5ApplicableRequirementsStatus.Missing);
        if (head.CurrentRevisionId == Guid.Empty || head.CurrentRevisionNumber <= 0)
            throw new InvalidDataException("Persisted requirements head failed integrity checks.");

        // Reuse the merged M5 verifier rather than invent a second applicability policy.
        return await new M5ApplicableRequirementsCandidate(context)
            .VerifyAsync(scope, head.CurrentRevisionId, cancellationToken);
    }

    internal async Task<M5ExactRequirementsResult> GetExactAsync(
        ProjectAuthorizationSnapshot scope, Guid revisionId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (revisionId == Guid.Empty) throw new ArgumentException("Exact revision required.", nameof(revisionId));
        if (!await AuthorizeAsync(scope, cancellationToken)) return new(M5ExactRequirementsStatus.Denied);
        var record = await context.Set<RequirementRevisionRecord>().AsNoTracking()
            .SingleOrDefaultAsync(r => r.ProjectId == scope.ProjectId && r.Id == revisionId, cancellationToken);
        if (record is null) return new(M5ExactRequirementsStatus.Missing);
        return new(M5ExactRequirementsStatus.Found, RequirementRevisionMapper.ToDomain(record));
    }

    private async Task<bool> AuthorizeAsync(ProjectAuthorizationSnapshot scope, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(scope);
        var tx = context.Database.CurrentTransaction
            ?? throw new InvalidOperationException("Requirements retrieval requires a caller-owned transaction.");
        if (tx.GetDbTransaction().IsolationLevel != IsolationLevel.ReadCommitted)
            throw new InvalidOperationException("Requirements retrieval requires ReadCommitted.");
        return await new ProjectMutationAuthorization(context)
            .LockAndCheckAsync(scope.ProjectId, scope.ActorId, scope.Version.Value, token);
    }

    private sealed class LockedHead
    {
        public Guid CurrentRevisionId { get; set; }
        public long CurrentRevisionNumber { get; set; }
    }
}
