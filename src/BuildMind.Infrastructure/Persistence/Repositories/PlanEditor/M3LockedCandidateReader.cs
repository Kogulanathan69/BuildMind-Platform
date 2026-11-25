using BuildMind.Infrastructure.Persistence.Records.PlanEditor;
using Microsoft.EntityFrameworkCore;

namespace BuildMind.Infrastructure.Persistence.Repositories.PlanEditor;

/// <summary>
/// Retrieves a project-, plan-, candidate- and owner-bound
/// snapshot under a row lock.
/// Caller must already hold the project authorization lock
/// and follow the agreed operation-specific lock order.
/// This component does not authorize or mutate candidates.
/// Not registered for production.
/// </summary>
internal sealed class M3LockedCandidateReader(BuildMindDbContext context)
{
    internal async Task<PlanEditCandidateRecord?> ReadAsync(
        Guid projectId,
        Guid planId,
        Guid candidateId,
        Guid trustedActorId,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        RequireIdentity(projectId, nameof(projectId));
        RequireIdentity(planId, nameof(planId));
        RequireIdentity(candidateId, nameof(candidateId));
        RequireIdentity(trustedActorId, nameof(trustedActorId));

        if (context.Database.CurrentTransaction is null)
            throw new InvalidOperationException(
                "Candidate locking requires an active protected transaction.");

        var rows = await context.Database.SqlQuery<LockedCandidateRow>($"""
            SELECT candidate_id AS CandidateId
            FROM plan_edit_candidates
            WHERE project_id = {projectId}
                AND plan_id = {planId}
                AND candidate_id = {candidateId}
                AND owner_id = {trustedActorId}
            FOR UPDATE
            """).ToListAsync(cancellationToken).ConfigureAwait(false);

        if (rows.Count == 0)
            return null;

        if (rows.Count != 1 ||
            rows[0].CandidateId != candidateId)
            throw new InvalidDataException(
                "Candidate lock result failed integrity checks.");

        var candidate = await context.Set<PlanEditCandidateRecord>()
            .AsNoTracking()
            .SingleOrDefaultAsync(
                row => row.ProjectId == projectId &&
                    row.PlanId == planId &&
                    row.CandidateId == candidateId &&
                    row.OwnerId == trustedActorId,
                cancellationToken)
            .ConfigureAwait(false);

        if (candidate is null)
            throw new InvalidDataException(
                "Locked candidate could not be retrieved.");

        cancellationToken.ThrowIfCancellationRequested();

        return candidate;
    }

    private static void RequireIdentity(Guid value, string parameter)
    {
        if (value == Guid.Empty)
            throw new ArgumentException(
                "A non-empty identity is required.", parameter);
    }

    private sealed class LockedCandidateRow
    {
        public Guid CandidateId { get; set; }
    }
}
