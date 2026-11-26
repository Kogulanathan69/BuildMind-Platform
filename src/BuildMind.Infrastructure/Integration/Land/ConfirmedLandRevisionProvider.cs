using BuildMind.Application.Features.PlanEditor.Integration;
using BuildMind.Infrastructure.Persistence;
using BuildMind.Infrastructure.Persistence.Records;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;

namespace BuildMind.Infrastructure.Integration.Land;

internal sealed class ConfirmedLandRevisionProvider(
    BuildMindDbContext context) : IConfirmedLandRevisionPort
{
    public async Task<ConfirmedLandRevision?> GetAsync(
        Guid projectId,
        Guid revisionId,
        CancellationToken cancellationToken)
    {
        if (projectId == Guid.Empty || revisionId == Guid.Empty)
            return null;

        var latestId = await context.Set<LandRevisionRecord>()
            .AsNoTracking()
            .Where(x => x.ProjectId == projectId)
            .OrderByDescending(x => x.RevisionNumber)
            .Select(x => (Guid?)x.Id)
            .FirstOrDefaultAsync(cancellationToken);

        if (latestId != revisionId)
            return null;

        var confirmed = await context.Set<LandConfirmationRecord>()
            .AsNoTracking()
            .AnyAsync(
                x => x.ProjectId == projectId &&
                     x.LandRevisionId == revisionId,
                cancellationToken);

        if (!confirmed)
            return null;

        var revision = await context.Set<LandRevisionRecord>()
            .AsNoTracking()
            .SingleOrDefaultAsync(
                x => x.ProjectId == projectId && x.Id == revisionId,
                cancellationToken);

        if (revision is null)
            return null;

        using var document = JsonDocument.Parse(revision.BoundaryGeometryJson);

        return new ConfirmedLandRevision(
            revision.ProjectId,
            revision.Id,
            revision.GeometrySchemaVersion,
            document.RootElement.Clone());
    }
}
