using BuildMind.API.Routing;

namespace BuildMind.API.Endpoints.PlanEditor;

/// <summary>
/// Development integration module for the two read-only Revision History routes.
/// Candidate mutation routes remain unavailable until their authoritative M4 persistence boundary exists.
/// </summary>
public sealed class PlanRevisionHistoryEndpointModule : IApiEndpointModule
{
    public void MapEndpoints(RouteGroupBuilder apiV1) =>
        PlanEditorEndpointModule.MapRevisionHistoryEndpoints(apiV1);
}
