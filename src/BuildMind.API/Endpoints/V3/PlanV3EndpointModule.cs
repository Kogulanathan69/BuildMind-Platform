using System.Text.Json;
using BuildMind.API.Routing;
using BuildMind.Application.Abstractions;
using BuildMind.Application.Features.V3;
using Microsoft.AspNetCore.Mvc;

namespace BuildMind.API.Endpoints.V3;

/// <summary>
/// Customer V3 routes (WP09-WP13): plan revisions, validated edits, refinement proposals and confirmation, requirements
/// revisions, server-side drawing artifacts. Every route requires authentication and is owner-scoped in the application
/// services; resources of other owners are indistinguishable from missing ones (404). STATUS: IMPLEMENTED_UNVERIFIED.
/// </summary>
public sealed class PlanV3EndpointModule : IApiEndpointModule
{
    public void MapEndpoints(RouteGroupBuilder apiV1)
    {
        var plans = apiV1.MapGroup("/v3/projects/{projectId:guid}/plans/{planId:guid}").WithTags("V3 plans").RequireAuthorization();
        plans.MapGet("/revisions", ListRevisions);
        plans.MapGet("/revisions/{revision:int}", GetRevision);
        plans.MapPost("/edits", Edit);
        plans.MapPost("/refinements", Refine);
        plans.MapPost("/refinements/{proposalId}/confirm", Confirm);
        plans.MapPost("/refinements/{proposalId}/decline", Decline);
        plans.MapPost("/artifact-jobs", CreateArtifacts);

        var jobs = apiV1.MapGroup("/v3/artifact-jobs").WithTags("V3 artifacts").RequireAuthorization();
        jobs.MapGet("/{jobId:guid}", GetJob);
        jobs.MapPost("/{jobId:guid}/cancel", CancelJob);
        apiV1.MapGet("/v3/artifacts/{artifactId:guid}/download", Download).WithTags("V3 artifacts").RequireAuthorization();

        apiV1.MapPut("/v3/projects/{projectId:guid}/requirements", SaveRequirements).WithTags("V3 requirements").RequireAuthorization();
        apiV1.MapGet("/v3/projects/{projectId:guid}/requirements", ListRequirements).WithTags("V3 requirements").RequireAuthorization();
    }

    public sealed record EditBody(int ExpectedRevision, IReadOnlyList<JsonElement> Operations, JsonElement? Requirements,
        Dictionary<string, string>? SlotOfSpace);
    public sealed record RefineBody(int ExpectedRevision, string Request, JsonElement? Requirements, Dictionary<string, string>? SlotOfSpace);
    public sealed record ArtifactBody(int Revision, IReadOnlyList<string> Kinds, string IdempotencyKey);
    public sealed record RequirementsBody(int ExpectedRevision, JsonElement Requirements, JsonElement Rooms, int FloorCount);

    private static Guid? User(ICurrentUser user) => user.IsAuthenticated ? user.UserId : null;

    private static IResult Map<T>(V3Outcome<T> outcome, Func<T, object>? shape = null) => outcome.Status switch
    {
        V3Status.Ok => Results.Ok(shape is null ? outcome.Value : shape(outcome.Value!)),
        V3Status.NotFound => Results.Problem(statusCode: 404, title: "Not found", extensions: Ext(outcome.Code)),
        V3Status.Invalid => Results.Problem(statusCode: 400, title: "Invalid request", extensions: Ext(outcome.Code)),
        V3Status.Conflict => Results.Problem(statusCode: 409, title: "Conflict", detail: outcome.Detail, extensions: Ext(outcome.Code)),
        V3Status.Rejected => Results.Problem(statusCode: 422, title: "Rejected", detail: outcome.Detail, extensions: Ext(outcome.Code)),
        _ => Results.Problem(statusCode: 503, title: "Service unavailable", extensions: Ext(outcome.Code)),
    };

    private static Dictionary<string, object?> Ext(string? code) => new() { ["code"] = code };

    private static object RevisionView(V3PlanRevision r) => new
    {
        r.PlanId, r.Revision, r.IntegrityHash, r.ParentIntegrityHash, r.Source, r.ChangeSummary, r.CreatedAtUtc,
        geometry = JsonDocument.Parse(r.GeometryJson).RootElement,
    };

    private static async Task<IResult> ListRevisions(Guid projectId, Guid planId, [FromServices] ICurrentUser user,
        [FromServices] IV3PlanRevisionStore store, CancellationToken ct)
    {
        if (User(user) is not Guid id) return Results.Unauthorized();
        var list = await store.ListAsync(id, projectId, planId, ct);
        return list.Count == 0 ? Results.NotFound() : Results.Ok(list.Select(r => new
        {
            r.Revision, r.IntegrityHash, r.ParentIntegrityHash, r.Source, r.ChangeSummary, r.CreatedAtUtc,
        }));
    }

    private static async Task<IResult> GetRevision(Guid projectId, Guid planId, int revision, [FromServices] ICurrentUser user,
        [FromServices] IV3PlanRevisionStore store, CancellationToken ct)
    {
        if (User(user) is not Guid id) return Results.Unauthorized();
        var r = await store.GetAsync(id, projectId, planId, revision, ct);
        return r is null ? Results.NotFound() : Results.Ok(RevisionView(r));
    }

    private static async Task<IResult> Edit(Guid projectId, Guid planId, [FromBody] EditBody body, [FromServices] ICurrentUser user,
        [FromServices] V3PlanEditingService service, CancellationToken ct)
    {
        if (User(user) is not Guid id) return Results.Unauthorized();
        var outcome = await service.EditAsync(id, projectId, planId, body.ExpectedRevision, body.Operations ?? [], body.Requirements,
            body.SlotOfSpace, ct);
        return Map(outcome, r => new
        {
            r.Status, revision = r.Revision is null ? null : RevisionView(r.Revision), r.Rejections, r.Warnings, r.Changes, r.Diff,
        });
    }

    private static async Task<IResult> Refine(Guid projectId, Guid planId, [FromBody] RefineBody body, [FromServices] ICurrentUser user,
        [FromServices] V3AiRefinementService service, CancellationToken ct)
    {
        if (User(user) is not Guid id) return Results.Unauthorized();
        // AI provider first when configured; the labelled rule interpreter is the fallback (response says which ran).
        return Map(await service.RefineAsync(id, projectId, planId, body.ExpectedRevision, body.Request ?? "", body.Requirements,
            body.SlotOfSpace, ct), r => r);
    }

    private static async Task<IResult> Confirm(Guid projectId, Guid planId, string proposalId, [FromServices] ICurrentUser user,
        [FromServices] V3PlanEditingService service, CancellationToken ct)
    {
        if (User(user) is not Guid id) return Results.Unauthorized();
        return Map(await service.ConfirmAsync(id, projectId, planId, proposalId, ct), r => new
        {
            r.Status, revision = r.Revision is null ? null : RevisionView(r.Revision), r.Warnings, r.Changes, r.Diff,
        });
    }

    private static async Task<IResult> Decline(Guid projectId, Guid planId, string proposalId, [FromServices] ICurrentUser user,
        [FromServices] V3PlanEditingService service, CancellationToken ct)
    {
        if (User(user) is not Guid id) return Results.Unauthorized();
        return Map(await service.DeclineAsync(id, projectId, planId, proposalId, ct));
    }

    private static async Task<IResult> CreateArtifacts(Guid projectId, Guid planId, [FromBody] ArtifactBody body,
        [FromServices] ICurrentUser user, [FromServices] ArtifactJobService service, CancellationToken ct)
    {
        if (User(user) is not Guid id) return Results.Unauthorized();
        var outcome = await service.CreateAsync(id, projectId, planId, body.Revision, body.Kinds ?? [], body.IdempotencyKey ?? "", ct);
        return outcome.Status == V3Status.Ok
            ? Results.Accepted($"/api/v1/v3/artifact-jobs/{outcome.Value!.Id}", JobView(outcome.Value!, []))
            : Map(outcome);
    }

    private static object JobView(ArtifactJob j, IReadOnlyList<ArtifactRecord> files) => new
    {
        j.Id, j.ProjectId, j.PlanId, j.Revision, j.GeometryHash, j.Kinds, j.State, j.Attempts, j.CancelRequested, j.FailureCode,
        progress = new { done = j.ArtifactsDone, total = j.Kinds.Count },
        j.CreatedAtUtc, j.CompletedAtUtc,
        artifacts = files.Select(f => new
        {
            f.Id, f.Kind, f.FileName, f.MediaType, f.SizeBytes, f.Sha256, f.GeometryHash, f.Revision, f.DrawingsVersion, f.ExpiresAtUtc,
            downloadUrl = $"/api/v1/v3/artifacts/{f.Id}/download",
        }),
    };

    private static async Task<IResult> GetJob(Guid jobId, [FromServices] ICurrentUser user, [FromServices] IArtifactJobStore jobs,
        [FromServices] IArtifactRecordStore records, CancellationToken ct)
    {
        if (User(user) is not Guid id) return Results.Unauthorized();
        var job = await jobs.GetAsync(id, jobId, ct);
        return job is null ? Results.NotFound() : Results.Ok(JobView(job, await records.ListForJobAsync(id, jobId, ct)));
    }

    private static async Task<IResult> CancelJob(Guid jobId, [FromServices] ICurrentUser user, [FromServices] ArtifactJobService service,
        CancellationToken ct)
    {
        if (User(user) is not Guid id) return Results.Unauthorized();
        return Map(await service.CancelAsync(id, jobId, ct), j => JobView(j, []));
    }

    private static async Task<IResult> Download(Guid artifactId, HttpContext context, [FromServices] ICurrentUser user,
        [FromServices] ArtifactJobService service, CancellationToken ct)
    {
        if (User(user) is not Guid id) return Results.Unauthorized();
        var outcome = await service.DownloadAsync(id, artifactId, ct);
        if (outcome.Status != V3Status.Ok)
            return Map(outcome);
        var file = outcome.Value!;
        context.Response.Headers["Cache-Control"] = "private, no-store";
        context.Response.Headers["X-Content-Type-Options"] = "nosniff";
        context.Response.Headers["X-BuildMind-Geometry-Hash"] = file.Record.GeometryHash;
        context.Response.Headers["X-BuildMind-Plan-Revision"] = file.Record.Revision.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return Results.File(file.Content, file.Record.MediaType, file.Record.FileName);
    }

    private static async Task<IResult> SaveRequirements(Guid projectId, [FromBody] RequirementsBody body, [FromServices] ICurrentUser user,
        [FromServices] RequirementsV3Service service, CancellationToken ct)
    {
        if (User(user) is not Guid id) return Results.Unauthorized();
        return Map(await service.SaveAsync(id, projectId, body.ExpectedRevision, body.Requirements, body.Rooms, body.FloorCount, ct), r => new
        {
            r.Revision, r.PayloadSha256, r.Valid, conflicts = JsonDocument.Parse(r.ConflictsJson).RootElement, r.CreatedAtUtc,
        });
    }

    private static async Task<IResult> ListRequirements(Guid projectId, [FromServices] ICurrentUser user, [FromServices] IRequirementsV3Store store,
        CancellationToken ct)
    {
        if (User(user) is not Guid id) return Results.Unauthorized();
        var list = await store.ListAsync(id, projectId, ct);
        return Results.Ok(list.Select(r => new
        {
            r.Revision, r.PayloadSha256, r.Valid, r.CreatedAtUtc, requirements = JsonDocument.Parse(r.PayloadJson).RootElement,
            conflicts = JsonDocument.Parse(r.ConflictsJson).RootElement,
        }));
    }
}
