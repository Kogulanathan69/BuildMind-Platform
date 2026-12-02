using BuildMind.API.Routing;
using BuildMind.Application.Features.Requirements.Contracts;
using BuildMind.Application.Features.Requirements.Services;

namespace BuildMind.API.Endpoints.Requirements;

/// <summary>
/// Owner-scoped catalogue read endpoint for explicit Captain integration.
/// </summary>
public sealed class RequirementsCatalogueEndpointModule : IApiEndpointModule
{
    public void MapEndpoints(RouteGroupBuilder apiV1)
    {
        ArgumentNullException.ThrowIfNull(apiV1);

        apiV1.MapGet(
                "/projects/{id}/requirements/catalogue",
                GetAsync)
            .WithTags("Requirements")
            .WithName("GetProjectRequirementsCatalogue")
            .RequireAuthorization()
            .Produces<RequirementCatalogue>(200)
            .ProducesProblem(400)
            .ProducesProblem(401)
            .ProducesProblem(404)
            .ProducesProblem(500)
            .ProducesProblem(503)
            .ProducesProblem(504);
    }

    private static async Task<IResult> GetAsync(
        string id,
        HttpContext context,
        RequirementsCatalogueReadService service,
        CancellationToken cancellationToken)
    {
        context.Response.Headers.CacheControl = "no-store";

        if (!Guid.TryParse(id, out var projectId) ||
            projectId == Guid.Empty)
        {
            return RequirementsEndpointModule.InvalidProject();
        }

        var result = await service.GetAsync(
            projectId, cancellationToken);

        return result.Status switch
        {
            RequirementsOperationStatus.Success
                when result.Catalogue is not null =>
                    Results.Ok(result.Catalogue),

            RequirementsOperationStatus.Unauthenticated =>
                RequirementsEndpointModule.Problem(401),

            RequirementsOperationStatus.NotFound =>
                RequirementsEndpointModule.Problem(404),

            RequirementsOperationStatus.DependencyUnavailable =>
                RequirementsEndpointModule.Problem(503),

            RequirementsOperationStatus.DependencyTimeout =>
                RequirementsEndpointModule.Problem(504),

            _ => RequirementsEndpointModule.Problem(500)
        };
    }
}
