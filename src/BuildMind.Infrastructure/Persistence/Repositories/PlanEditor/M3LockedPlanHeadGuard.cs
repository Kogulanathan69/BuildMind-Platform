using BuildMind.Application.Features.PlanEditor.Integration;
using BuildMind.Infrastructure.Persistence.Records.PlanEditor;
using Microsoft.EntityFrameworkCore;

namespace BuildMind.Infrastructure.Persistence.Repositories.PlanEditor;

internal enum M3LockedPlanHeadStatus
{
    NotFound,
    StaleHead,
    BaseInputMismatch,
    Matches
}

/// <summary>
/// Reads the locked plan head after the project authorization lock has been acquired.
/// This checks base revision bindings only; it does not establish current land or
/// requirements authority, validate candidate geometry, or authorize a write.
/// </summary>
internal sealed class M3LockedPlanHeadGuard(BuildMindDbContext context)
{
    internal async Task<M3LockedPlanHeadStatus> CheckAsync(
        CandidateCreateMutationRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        if (context.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Plan head lock requires an active protected transaction.");

        var scope = request.Scope;
        var rows = await context.Database.SqlQuery<LockedPlanRow>($"""
            SELECT head_revision_id AS HeadRevisionId
            FROM plans
            WHERE project_id = {scope.ProjectId} AND plan_id = {scope.PlanId}
            FOR UPDATE
            """).ToListAsync(cancellationToken).ConfigureAwait(false);

        var row = rows.SingleOrDefault();
        if (row is null)
            return M3LockedPlanHeadStatus.NotFound;
        if (row.HeadRevisionId != request.ExpectedBaseRevisionId)
            return M3LockedPlanHeadStatus.StaleHead;

        var revision = await context.Set<PlanRevisionRecord>().AsNoTracking()
            .Where(r => r.ProjectId == scope.ProjectId &&
                r.PlanId == scope.PlanId && r.RevisionId == request.ExpectedBaseRevisionId)
            .Select(r => new { r.LandRevisionId, r.RequirementsRevisionId, r.VersionNumber })
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);

        if (revision is null || revision.VersionNumber <= 0)
            throw new InvalidDataException("Persisted plan head failed integrity checks.");

        return CompareBaseInputs(request, revision.LandRevisionId, revision.RequirementsRevisionId);
    }

    internal static M3LockedPlanHeadStatus CompareBaseInputs(
        CandidateCreateMutationRequest request, Guid landRevisionId, Guid requirementsRevisionId)
    {
        ArgumentNullException.ThrowIfNull(request);
        return landRevisionId == request.LandRevisionId &&
            requirementsRevisionId == request.RequirementsRevisionId
            ? M3LockedPlanHeadStatus.Matches
            : M3LockedPlanHeadStatus.BaseInputMismatch;
    }

    private sealed class LockedPlanRow
    {
        public Guid? HeadRevisionId { get; set; }
    }
}
