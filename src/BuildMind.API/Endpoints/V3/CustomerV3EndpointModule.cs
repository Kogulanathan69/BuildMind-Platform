using BuildMind.API.Routing;
using BuildMind.Application.Abstractions;
using BuildMind.Application.Features.V3;
using Microsoft.AspNetCore.Mvc;
using P = BuildMind.API.Endpoints.V3.PlanV3EndpointModule;

namespace BuildMind.API.Endpoints.V3;

/// <summary>
/// Customer V3 reads (WP06, WP07): the buildable envelope of a project and the alternatives a generation job
/// produced, with the comparison table. Owner-scoped; another owner's project is indistinguishable from a missing
/// one. Results carry the land revision and published rule-set version they were computed from, so a stale answer
/// can be recognised rather than mistaken for the current one. STATUS: IMPLEMENTED_UNVERIFIED.
/// </summary>
public sealed class CustomerV3EndpointModule : IApiEndpointModule
{
    public void MapEndpoints(RouteGroupBuilder apiV1)
    {
        var projects = apiV1.MapGroup("/v3/projects/{projectId:guid}").WithTags("V3 customer").RequireAuthorization();
        projects.MapGet("/envelope", Envelope);
        projects.MapGet("/generation-jobs/{jobId:guid}/outcome", Outcome);
        projects.MapGet("/generation-jobs/{jobId:guid}/alternatives", Alternatives);
        projects.MapGet("/generation-jobs/{jobId:guid}/alternatives/comparison", Comparison);
    }

    private static async Task<IResult> Envelope(Guid projectId, [FromServices] ICurrentUser user,
        [FromServices] V3CustomerViewService service, CancellationToken ct)
    {
        if (P.User(user) is not Guid id) return Results.Unauthorized();
        return P.Map(await service.EnvelopeAsync(id, projectId, ct), v => new
        {
            v.ProjectId, v.LandRevisionId, v.RuleSetVersion, v.ComputedAtUtc, envelope = v.Document,
        });
    }

    private static async Task<IResult> Outcome(Guid projectId, Guid jobId, [FromServices] ICurrentUser user,
        [FromServices] V3CustomerViewService service, CancellationToken ct)
    {
        if (P.User(user) is not Guid id) return Results.Unauthorized();
        return P.Map(await service.GenerationOutcomeAsync(id, projectId, jobId, ct));
    }

    private static async Task<IResult> Alternatives(Guid projectId, Guid jobId, [FromServices] ICurrentUser user,
        [FromServices] V3CustomerViewService service, CancellationToken ct)
    {
        if (P.User(user) is not Guid id) return Results.Unauthorized();
        return P.Map(await service.AlternativesAsync(id, projectId, jobId, ct), list => (object)list.Select(Shape));
    }

    private static async Task<IResult> Comparison(Guid projectId, Guid jobId, [FromServices] ICurrentUser user,
        [FromServices] V3CustomerViewService service, CancellationToken ct)
    {
        if (P.User(user) is not Guid id) return Results.Unauthorized();
        var outcome = await service.AlternativesAsync(id, projectId, jobId, ct);
        return outcome.Status == V3Status.Ok
            ? Results.Ok(V3CustomerViewService.Compare(outcome.Value!))
            : P.Map(outcome, _ => (object)new { });
    }

    private static object Shape(V3AlternativeSummary a) => new
    {
        a.AlternativeId, a.PlanId, a.Strategy, a.Footprint, a.Floors, a.GrossFloorAreaM2, a.NetUsableM2, a.RoomCount,
        a.ParkingBays, a.CirculationShare, a.QualityScore, a.RequirementsStatus, a.EvidenceStatus, a.Warnings,
        detail = a.Detail,
    };
}
