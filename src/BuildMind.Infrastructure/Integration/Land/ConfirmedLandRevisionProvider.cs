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

        var revision = await context.Set<LandRevisionRecord>()
            .AsNoTracking()
            .Where(x => x.ProjectId == projectId && x.Id == revisionId)
            .Where(x => !context.Set<LandRevisionRecord>()
                .Any(other =>
                    other.ProjectId == x.ProjectId &&
                    other.RevisionNumber > x.RevisionNumber))
            .Where(x => context.Set<LandConfirmationRecord>()
                .Any(confirmation =>
                    confirmation.ProjectId == x.ProjectId &&
                    confirmation.LandRevisionId == x.Id))
            .Select(x => new
            {
                x.ProjectId,
                x.Id,
                x.GeometrySchemaVersion,
                x.BoundaryGeometryJson
            })
            .SingleOrDefaultAsync(cancellationToken);

        if (revision is null)
            return null;

        try
        {
            using var document = JsonDocument.Parse(revision.BoundaryGeometryJson);

            if (document.RootElement.ValueKind != JsonValueKind.Object)
                return null;

            return new ConfirmedLandRevision(
                revision.ProjectId,
                revision.Id,
                revision.GeometrySchemaVersion,
                document.RootElement.Clone());
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
