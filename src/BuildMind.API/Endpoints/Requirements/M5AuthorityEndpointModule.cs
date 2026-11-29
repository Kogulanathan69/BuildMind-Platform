using BuildMind.API.Routing;
using BuildMind.Infrastructure.CaptainIntegration;

namespace BuildMind.API.Endpoints.Requirements;

public sealed record M5ConfirmHttpRequest(Guid ConfirmationId, bool ExplicitConfirmation);
public sealed record M5RevokeHttpRequest(Guid ConfirmationId, Guid OperationId);

public sealed class M5AuthorityEndpointModule : IApiEndpointModule
{
    public void MapEndpoints(RouteGroupBuilder apiV1)
    {
        var group = apiV1.MapGroup("/projects/{projectId:guid}/requirements").WithTags("Requirements Authority").RequireAuthorization();
        group.MapGet("/authority", CurrentAsync).WithName("M5GetCurrentAuthority").Produces<M5RuntimeResult>();
        group.MapGet("/authority/{revisionId:guid}", ExactAsync).WithName("M5GetExactAuthority").Produces<M5RuntimeResult>();
        group.MapPost("/authority/{revisionId:guid}/confirm", ConfirmAsync).WithName("M5ConfirmRequirements").Produces<M5RuntimeResult>();
        group.MapPost("/authority/{revisionId:guid}/revoke", RevokeAsync).WithName("M5RevokeRequirements").Produces<M5RuntimeResult>();
    }
    private static async Task<IResult> CurrentAsync(Guid projectId, HttpContext http, IM5RuntimeAuthority service, CancellationToken token) =>
        Map(http, await service.GetAsync(projectId, null, token), false);
    private static async Task<IResult> ExactAsync(Guid projectId, Guid revisionId, HttpContext http, IM5RuntimeAuthority service, CancellationToken token) =>
        Map(http, await service.GetAsync(projectId, revisionId, token), false);
    private static async Task<IResult> ConfirmAsync(Guid projectId, Guid revisionId, M5ConfirmHttpRequest body, HttpContext http, IM5RuntimeAuthority service, CancellationToken token) =>
        body.ExplicitConfirmation ? Map(http, await service.ConfirmAsync(projectId, revisionId, body.ConfirmationId, token), true)
            : Map(http, new("Invalid"), true);
    private static async Task<IResult> RevokeAsync(Guid projectId, Guid revisionId, M5RevokeHttpRequest body, HttpContext http, IM5RuntimeAuthority service, CancellationToken token) =>
        Map(http, await service.RevokeAsync(projectId, revisionId, body.ConfirmationId, body.OperationId, token), true);
    private static IResult Map(HttpContext http, M5RuntimeResult result, bool mutation)
    {
        http.Response.Headers.CacheControl = "no-store";
        return result.Status switch
        {
            "Unauthenticated" => Results.StatusCode(401),
            "Denied" or "Missing" => Results.NotFound(),
            "Invalid" => Results.BadRequest(),
            "PolicyUnavailable" => Results.Json(result, statusCode: 503),
            "Stale" or "Conflict" or "InvalidRequirements" => Results.Json(result, statusCode: 409),
            "Confirmed" or "Revoked" => Results.Ok(result),
            "Unconfirmed" when !mutation => Results.Ok(result),
            _ => Results.Conflict()
        };
    }
}
