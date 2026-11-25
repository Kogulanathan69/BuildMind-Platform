using BuildMind.Application.Features.PlanEditor.Integration;
using Microsoft.EntityFrameworkCore;

namespace BuildMind.Infrastructure.Persistence.Repositories.PlanEditor;

internal enum M3LockedRequirementsHeadStatus
{
    Missing,
    Stale,
    Matches
}

/// <summary>
/// Locks an existing project requirements head within the caller's protected transaction.
/// Caller must first acquire project authorization and follow the shared lock order.
/// A match is not proof of current land authority or authorization to persist a candidate.
/// Missing heads must abort the mutation; no gap-lock guarantee is assumed.
/// </summary>
internal sealed class M3LockedRequirementsHeadGuard(BuildMindDbContext context)
{
    internal Task<M3LockedRequirementsHeadStatus> CheckAsync(
        CandidateCreateMutationRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        return CheckAsync(
            request.Scope.ProjectId,
            request.RequirementsRevisionId,
            cancellationToken);
    }

    internal async Task<M3LockedRequirementsHeadStatus> CheckAsync(
        Guid projectId,
        Guid expectedRequirementsRevisionId,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (projectId == Guid.Empty)
            throw new ArgumentException(
                "Project identity is required.", nameof(projectId));

        if (expectedRequirementsRevisionId == Guid.Empty)
            throw new ArgumentException(
                "Expected revision is required.",
                nameof(expectedRequirementsRevisionId));
        if (context.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Requirements head lock requires an active protected transaction.");

        var rows = await context.Database.SqlQuery<LockedRequirementsRow>($"""
            SELECT current_revision_id AS CurrentRevisionId,
                   current_revision_number AS CurrentRevisionNumber
            FROM project_requirement_heads
            WHERE project_id = {projectId}
            FOR UPDATE
            """).ToListAsync(cancellationToken).ConfigureAwait(false);

        var row = rows.SingleOrDefault();
        return Compare(expectedRequirementsRevisionId, row?.CurrentRevisionId, row?.CurrentRevisionNumber);
    }

    internal static M3LockedRequirementsHeadStatus Compare(
        Guid expected, Guid? actual, long? revisionNumber)
    {
        if (expected == Guid.Empty)
            throw new ArgumentException("Expected revision is required.", nameof(expected));
        if (actual is null && revisionNumber is null)
            return M3LockedRequirementsHeadStatus.Missing;
        if (actual is null || actual == Guid.Empty || revisionNumber is null or <= 0)
            throw new InvalidDataException("Persisted requirements head failed integrity checks.");
        return actual == expected ? M3LockedRequirementsHeadStatus.Matches : M3LockedRequirementsHeadStatus.Stale;
    }

    private sealed class LockedRequirementsRow
    {
        public Guid CurrentRevisionId { get; set; }
        public long CurrentRevisionNumber { get; set; }
    }
}
