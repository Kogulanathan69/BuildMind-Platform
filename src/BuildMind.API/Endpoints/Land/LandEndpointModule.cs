using BuildMind.API.Routing;
using BuildMind.Application.Abstractions.Errors;
using BuildMind.Application.Features.Land.Services;

namespace BuildMind.API.Endpoints.Land;

public sealed class LandEndpointModule : IApiEndpointModule
{
    public void MapEndpoints(RouteGroupBuilder apiV1)
    {
        ArgumentNullException.ThrowIfNull(apiV1);

        var group = apiV1
            .MapGroup("/projects/{id}/land")
            .WithTags("Land")
            .RequireAuthorization();

        group.MapGet("", GetLatestAsync)
            .WithName("GetLatestProjectLandRevision");
    }

    private static async Task<IResult> GetLatestAsync(
        string id,
        HttpContext context,
        LandRevisionService service,
        CancellationToken cancellationToken)
    {
        context.Response.Headers.CacheControl = "no-store";

        if (!Guid.TryParse(id, out Guid projectId) || projectId == Guid.Empty)
            return Results.BadRequest(new { code = "INVALID_PROJECT_ID" });

        try
        {
            var revision = await service.GetLatestAsync(
                projectId, cancellationToken);

            if (revision is null)
                return Results.NotFound();

            return Results.Ok(new
            {
                revision.Id,
                revision.ProjectId,
                revision.RevisionNumber,
                revision.GeometrySchemaVersion,
                revision.BoundaryGeometryJson,
                revision.GeometryHash,
                revision.AreaM2,
                revision.PerimeterM,
                revision.ReportedArea,
                revision.Location,
                revision.CreatedAtUtc
            });
        }
        catch (UnauthenticatedAccessException)
        {
            return Results.Problem(statusCode: 401);
        }
        catch (KeyNotFoundException)
        {
            return Results.NotFound();
        }
        catch (ArgumentException)
        {
            return Results.BadRequest(new { code = "INVALID_REQUEST" });
        }
    }
}
