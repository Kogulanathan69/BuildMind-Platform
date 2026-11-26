using BuildMind.Application.Features.Land.Abstractions;
using Microsoft.AspNetCore.Mvc;
using BuildMind.API.Routing;
using BuildMind.Application.Abstractions.Errors;
using BuildMind.Application.Features.Land.Contracts;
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

        group.MapPost("/validate", ValidateGeometryAsync)
            .WithName("ValidateProjectLandGeometry");

        group.MapPost("/edit", EditBoundaryAsync)
            .WithName("EditProjectLandBoundary");

        group.MapPost("/{revisionId:guid}/confirm", ConfirmLandAsync)
            .WithName("ConfirmProjectLandRevision");
    }

    private static async Task<IResult> GetLatestAsync(
        string id,
        HttpContext context,
        [FromServices] LandRevisionService service,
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

    private static async Task<IResult> ConfirmLandAsync(
        string id,
        Guid revisionId,
        HttpContext context,
        [FromServices] LandConfirmationService service,
        CancellationToken cancellationToken)
    {
        context.Response.Headers.CacheControl = "no-store";

        if (!Guid.TryParse(id, out Guid projectId) || projectId == Guid.Empty ||
            revisionId == Guid.Empty)
            return Results.BadRequest(new { code = "INVALID_CONFIRMATION_ID" });

        try
        {
            var result = await service.ConfirmAsync(
                projectId, revisionId, cancellationToken);

            if (result.Status == LandConfirmationSaveStatus.RevisionConflict)
                return Results.Conflict(new { code = "LAND_REVISION_NOT_LATEST" });

            if (result.Status == LandConfirmationSaveStatus.ProjectNotFound)
                return Results.NotFound();

            if (result.Status == LandConfirmationSaveStatus.ReviewRequired)
                return Results.UnprocessableEntity(new
                {
                    code = "SURVEY_AREA_REVIEW_REQUIRED"
                });

            return Results.Ok(new
            {
                result.ConfirmationId,
                projectId,
                revisionId,
                result.ConfirmedAtUtc,
                legalBoundaryVerified = false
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
    private static async Task<IResult> EditBoundaryAsync(
        string id,
        HttpContext context,
        LandBoundaryEditRequest request,
        [FromServices] LandBoundaryEditService service,
        CancellationToken cancellationToken)
    {
        context.Response.Headers.CacheControl = "no-store";

        if (!Guid.TryParse(id, out Guid projectId) || projectId == Guid.Empty)
            return Results.BadRequest(new { code = "INVALID_PROJECT_ID" });

        try
        {
            var result = await service.EditAsync(
                projectId, request, cancellationToken);

            if (result.Status == LandBoundaryEditStatus.InvalidGeometry)
                return Results.UnprocessableEntity(new { code = result.DiagnosticCode });

            if (result.Status == LandBoundaryEditStatus.RevisionConflict)
                return Results.Conflict(new { code = result.DiagnosticCode });

            var revision = result.Revision!;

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
    private static async Task<IResult> ValidateGeometryAsync(
        string id,
        HttpContext context,
        LandGeometryValidationRequest request,
        [FromServices] LandGeometryValidationService service,
        CancellationToken cancellationToken)
    {
        context.Response.Headers.CacheControl = "no-store";

        if (!Guid.TryParse(id, out Guid projectId) || projectId == Guid.Empty)
            return Results.BadRequest(new { code = "INVALID_PROJECT_ID" });

        try
        {
            var result = await service.ValidateAsync(
                projectId, request, cancellationToken);

            return Results.Ok(result);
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
