using BuildMind.API.Errors;
using BuildMind.Application.Features.Projects.DTOs;
using BuildMind.Application.Features.Projects.Services;
using Microsoft.AspNetCore.Mvc;

namespace BuildMind.API.Routing;

public sealed class ProjectEndpointModule : IApiEndpointModule
{
    public void MapEndpoints(RouteGroupBuilder apiV1)
    {
        var projects = apiV1.MapGroup("/projects")
            .WithTags("Projects")
            .RequireAuthorization();

        projects.MapPost("", CreateAsync).Produces(201);
        projects.MapGet("", ListAsync);
        projects.MapGet("/{id:guid}", GetAsync);
        projects.MapPatch("/{id:guid}", UpdateAsync);
    }

    private static async Task<IResult> CreateAsync(
        CreateProjectRequest request,
        HttpContext context,
        [FromServices] ProjectService service,
        CancellationToken cancellationToken)
    {
        context.Response.Headers["Cache-Control"] = "no-store";

        string? idempotencyKey = null;
        if (context.Request.Headers.TryGetValue("Idempotency-Key", out var keyValues))
        {
            if (keyValues.Count != 1 || string.IsNullOrWhiteSpace(keyValues[0]))
                return CreateProblem(400, "Invalid idempotency key.");
            idempotencyKey = keyValues[0]!.Trim();
        }

        var result = await service.CreateWithIdempotencyAsync(
            request, idempotencyKey, cancellationToken);

        if (result.Status == ProjectOperationStatus.Success)
        {
            var outcome = result.Value!;
            var location = $"/api/v1/projects/{outcome.Project.Id}";
            if (!outcome.Created)
            {
                context.Response.Headers.Location = location;
                return Results.Ok(outcome.Project);
            }
            return Results.Created(location, outcome.Project);
        }

        return MapResult(result);
    }

    private static async Task<IResult> ListAsync(
        HttpContext context,
        [FromServices] ProjectService service,
        CancellationToken cancellationToken)
    {
        context.Response.Headers["Cache-Control"] = "no-store";

        if (!TryParseBoundedQueryInt(context.Request.Query, "offset", 0, 0, ProjectService.MaxPageOffset, out var offset)
            || !TryParseBoundedQueryInt(context.Request.Query, "limit", ProjectService.DefaultPageLimit, 1, ProjectService.MaxPageLimit, out var limit))
        {
            return CreateProblem(400, "Invalid pagination parameters.");
        }

        var result = await service.ListPagedAsync(offset, limit, cancellationToken);
        if (result.Status == ProjectOperationStatus.Success)
        {
            var page = result.Value!;
            context.Response.Headers["X-Pagination-Offset"] = page.Offset.ToString(System.Globalization.CultureInfo.InvariantCulture);
            context.Response.Headers["X-Pagination-Limit"] = page.Limit.ToString(System.Globalization.CultureInfo.InvariantCulture);
            context.Response.Headers["X-Pagination-Total"] = page.TotalCount.ToString(System.Globalization.CultureInfo.InvariantCulture);
            context.Response.Headers["X-Pagination-Has-More"] = page.HasMore ? "true" : "false";
            return Results.Ok(page.Items);
        }

        return MapResult(result);
    }

    private static bool TryParseBoundedQueryInt(
        IQueryCollection query,
        string name,
        int defaultValue,
        int minimum,
        int maximum,
        out int parsed)
    {
        parsed = defaultValue;
        if (!query.TryGetValue(name, out var values))
            return true;
        if (values.Count != 1 || string.IsNullOrWhiteSpace(values[0]))
            return false;
        return int.TryParse(values[0], System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out parsed)
            && parsed >= minimum && parsed <= maximum;
    }

    private static async Task<IResult> GetAsync(
        Guid id,
        HttpContext context,
        [FromServices] ProjectService service,
        CancellationToken cancellationToken)
    {
        context.Response.Headers["Cache-Control"] = "no-store";

        var result = await service.GetAsync(
            id, cancellationToken);

        return MapResult(result);
    }

    private static async Task<IResult> UpdateAsync(
        Guid id,
        UpdateProjectRequest request,
        HttpContext context,
        [FromServices] ProjectService service,
        CancellationToken cancellationToken)
    {
        context.Response.Headers["Cache-Control"] = "no-store";

        var result = await service.UpdateAsync(
            id, request, cancellationToken);

        return MapResult(result);
    }

    private static IResult MapResult<T>(
        ProjectOperationResult<T> result)
        where T : class
    {
        return result.Status switch
        {
            ProjectOperationStatus.Success =>
                Results.Ok(result.Value),

            ProjectOperationStatus.Unauthenticated =>
                CreateProblem(401, "Authentication is required."),

            ProjectOperationStatus.ValidationFailed =>
                CreateProblem(400, "Invalid project request."),

            ProjectOperationStatus.NotFound =>
                CreateProblem(404, "Project not found."),

            ProjectOperationStatus.RevisionConflict =>
                CreateProblem(409, "Project revision conflict."),

            _ => CreateProblem(500, "An internal error occurred.")
        };
    }

    private static IResult CreateProblem(
        int status, string detail)
    {
        var code = ProblemDetailsDefaults.GetDefaultCode(status)!;

        return Results.Problem(
            statusCode: status,
            detail: detail,
            type: ProblemDetailsDefaults.GetTypeForCode(code),
            extensions: new Dictionary<string, object?>
            {
                [ProblemDetailsDefaults.CodeExtension] = code
            });
    }
}