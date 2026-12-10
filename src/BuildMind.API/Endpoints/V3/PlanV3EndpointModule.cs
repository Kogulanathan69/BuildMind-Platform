using BuildMind.API.Endpoints.Planning;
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
        plans.MapGet("/revisions/{revision:int}/evidence", RevisionEvidence);
        plans.MapPost("/edits", Edit).RequireCurrentPlan();
        plans.MapPost("/refinements", Refine).RequireCurrentPlan();
        plans.MapPost("/refinements/{proposalId}/confirm", Confirm).RequireCurrentPlan();
        plans.MapPost("/refinements/{proposalId}/decline", Decline);
        plans.MapPost("/artifact-jobs", CreateArtifacts).RequireCurrentPlan();

        var jobs = apiV1.MapGroup("/v3/artifact-jobs").WithTags("V3 artifacts").RequireAuthorization();
        jobs.MapGet("/{jobId:guid}", GetJob);
        apiV1.MapGet("/v3/projects/{projectId:guid}/drawing-packages", ListDrawingPackages)
            .WithTags("V3 artifacts").RequireAuthorization();
        jobs.MapPost("/{jobId:guid}/cancel", CancelJob);
        apiV1.MapGet("/v3/artifacts/{artifactId:guid}/download", Download).WithTags("V3 artifacts").RequireAuthorization();

        apiV1.MapPut("/v3/projects/{projectId:guid}/requirements", SaveRequirements).WithTags("V3 requirements").RequireAuthorization();
        apiV1.MapGet("/v3/projects/{projectId:guid}/requirements", ListRequirements).WithTags("V3 requirements").RequireAuthorization();

        // Architect review of an exact revision (no approval state exists; see V3ArchitectReviewService).
        plans.MapPost("/reviews", SubmitReview).RequireCurrentPlan();
        apiV1.MapGet("/v3/projects/{projectId:guid}/reviews", ListOwnerReviews).WithTags("V3 architect review").RequireAuthorization();
        var reviews = apiV1.MapGroup("/v3/reviews").WithTags("V3 architect review").RequireAuthorization();
        reviews.MapGet("/assigned", ListAssignedReviews);
        reviews.MapGet("/{reviewId:guid}", GetReview);
        reviews.MapPost("/{reviewId:guid}/entries", AddReviewEntry);
        reviews.MapPost("/{reviewId:guid}/close", CloseReview);
        reviews.MapPost("/{reviewId:guid}/withdraw", WithdrawReview);
        reviews.MapGet("/{reviewId:guid}/artifacts/{artifactId:guid}/download", DownloadReviewArtifact);
    }

    public sealed record ReviewBody(int Revision, Guid ArtifactJobId, Guid ArchitectId, bool ExplicitConsent, string PolicyVersion, string? Note);
    public sealed record ReviewEntryBody(string Kind, string Text);
    public sealed record ReviewCloseBody(string Outcome);

    private const string ReviewDisclaimer =
        "Architect review comments only. Not a professional approval, certification or authority permit.";

    private static object ReviewShape(V3ArchitectReview r) => new
    {
        r.Id, r.ProjectId, r.PlanId, r.Revision, r.IntegrityHash, r.ArtifactJobId, r.ArchitectId, r.State, r.PolicyVersion, r.Entries,
        r.CreatedAtUtc, r.UpdatedAtUtc, r.Version, disclaimer = ReviewDisclaimer,
    };

    private static async Task<IResult> SubmitReview(Guid projectId, Guid planId, [FromBody] ReviewBody body, [FromServices] ICurrentUser user,
        [FromServices] V3ArchitectReviewService service, CancellationToken ct)
    {
        if (User(user) is not Guid id) return Results.Unauthorized();
        return Map(await service.SubmitAsync(id, projectId, planId, body.Revision, body.ArtifactJobId, body.ArchitectId, body.ExplicitConsent,
            body.PolicyVersion, body.Note, ct), ReviewShape);
    }

    private static async Task<IResult> ListOwnerReviews(Guid projectId, [FromServices] ICurrentUser user, [FromServices] IV3ArchitectReviewStore store,
        CancellationToken ct)
    {
        if (User(user) is not Guid id) return Results.Unauthorized();
        return Results.Ok((await store.ListForOwnerAsync(id, projectId, ct)).Select(ReviewShape));
    }

    private static async Task<IResult> ListAssignedReviews([FromServices] ICurrentUser user, [FromServices] IV3ArchitectReviewStore store,
        [FromServices] IV3ArchitectDirectory architects, CancellationToken ct)
    {
        if (User(user) is not Guid id) return Results.Unauthorized();
        if (!await architects.IsActiveArchitectAsync(id, ct)) return Results.Forbid();
        return Results.Ok((await store.ListForArchitectAsync(id, ct)).Where(r => r.State != ReviewStates.Withdrawn).Select(ReviewShape));
    }

    private static async Task<IResult> GetReview(Guid reviewId, [FromServices] ICurrentUser user, [FromServices] V3ArchitectReviewService service,
        CancellationToken ct)
    {
        if (User(user) is not Guid id) return Results.Unauthorized();
        return Map(await service.GetAsync(id, reviewId, ct), v => new
        {
            review = ReviewShape(v.Review), v.Superseded, v.LatestRevision,
            files = v.Files.Select(f => new
            {
                f.Id, f.Kind, f.FileName, f.MediaType, f.SizeBytes, f.Sha256, f.Revision,
                downloadUrl = $"/api/v1/v3/reviews/{v.Review.Id}/artifacts/{f.Id}/download",
            }),
        });
    }

    private static async Task<IResult> AddReviewEntry(Guid reviewId, [FromBody] ReviewEntryBody body, [FromServices] ICurrentUser user,
        [FromServices] V3ArchitectReviewService service, CancellationToken ct)
    {
        if (User(user) is not Guid id) return Results.Unauthorized();
        return Map(await service.AddEntryAsync(id, reviewId, body.Kind, body.Text, ct), ReviewShape);
    }

    private static async Task<IResult> CloseReview(Guid reviewId, [FromBody] ReviewCloseBody body, [FromServices] ICurrentUser user,
        [FromServices] V3ArchitectReviewService service, CancellationToken ct)
    {
        if (User(user) is not Guid id) return Results.Unauthorized();
        return Map(await service.CloseAsync(id, reviewId, body.Outcome, ct), ReviewShape);
    }

    private static async Task<IResult> WithdrawReview(Guid reviewId, [FromServices] ICurrentUser user, [FromServices] V3ArchitectReviewService service,
        CancellationToken ct)
    {
        if (User(user) is not Guid id) return Results.Unauthorized();
        return Map(await service.WithdrawAsync(id, reviewId, ct), ReviewShape);
    }

    private static async Task<IResult> DownloadReviewArtifact(Guid reviewId, Guid artifactId, HttpContext context, [FromServices] ICurrentUser user,
        [FromServices] V3ArchitectReviewService service, CancellationToken ct)
    {
        if (User(user) is not Guid id) return Results.Unauthorized();
        var outcome = await service.DownloadAsArchitectAsync(id, reviewId, artifactId, ct);
        if (outcome.Status != V3Status.Ok)
            return Map(outcome);
        var file = outcome.Value!;
        context.Response.Headers["Cache-Control"] = "private, no-store";
        context.Response.Headers["X-Content-Type-Options"] = "nosniff";
        context.Response.Headers["X-BuildMind-Geometry-Hash"] = file.Record.GeometryHash;
        return Results.File(file.Content, file.Record.MediaType, file.Record.FileName);
    }

    public sealed record EditBody(int ExpectedRevision, IReadOnlyList<JsonElement> Operations, JsonElement? Requirements,
        Dictionary<string, string>? SlotOfSpace);
    public sealed record RefineBody(int ExpectedRevision, string Request, JsonElement? Requirements, Dictionary<string, string>? SlotOfSpace);
    public sealed record ArtifactBody(int Revision, IReadOnlyList<string> Kinds, string IdempotencyKey);
    public sealed record RequirementsBody(int ExpectedRevision, JsonElement Requirements, JsonElement Rooms, int FloorCount);

    internal static Guid? User(ICurrentUser user) => user.IsAuthenticated ? user.UserId : null;

    internal static IResult Map<T>(V3Outcome<T> outcome, Func<T, object>? shape = null) => outcome.Status switch
    {
        V3Status.Ok => Results.Ok(shape is null ? outcome.Value : shape(outcome.Value!)),
        V3Status.NotFound => Results.Problem(statusCode: 404, title: "Not found", extensions: Ext(outcome.Code)),
        V3Status.Invalid => Results.Problem(statusCode: 400, title: "Invalid request", extensions: Ext(outcome.Code)),
        V3Status.Conflict => Results.Problem(statusCode: 409, title: "Conflict", detail: outcome.Detail, extensions: Ext(outcome.Code)),
        V3Status.Rejected => Results.Problem(statusCode: 422, title: "Rejected", detail: outcome.Detail, extensions: Ext(outcome.Code)),
        _ => Results.Problem(statusCode: 503, title: "Service unavailable", extensions: Ext(outcome.Code)),
    };

    internal static Dictionary<string, object?> Ext(string? code) => new() { ["code"] = code };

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

    private static async Task<IResult> RevisionEvidence(Guid projectId, Guid planId, int revision, [FromServices] ICurrentUser user,
        [FromServices] V3PlanEditingService service, CancellationToken ct)
    {
        if (User(user) is not Guid id) return Results.Unauthorized();
        return Map(await service.EvidenceAsync(id, projectId, planId, revision, ct), r => r);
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

    private static async Task<IResult> ListDrawingPackages(Guid projectId, [FromServices] ICurrentUser user,
        [FromServices] IV3ProjectOwnership ownership, [FromServices] IArtifactJobStore jobs,
        [FromServices] IArtifactRecordStore records, [FromServices] TimeProvider time, CancellationToken ct)
    {
        if (User(user) is not Guid id) return Results.Unauthorized();
        if (!await ownership.OwnsAsync(id, projectId, ct)) return Results.NotFound();
        var now = time.GetUtcNow().UtcDateTime;
        var packages = new List<object>();
        foreach (var job in await jobs.ListCompletedAsync(id, projectId, ct))
        {
            var sheets = (await records.ListForJobAsync(id, job.Id, ct))
                .Where(f => f.Kind == "SVG" && f.ExpiresAtUtc > now).ToArray();
            if (sheets.Length > 0) packages.Add(JobView(job, sheets));
        }
        return Results.Ok(packages);
    }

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
