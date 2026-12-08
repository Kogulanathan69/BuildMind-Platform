using BuildMind.API.Routing;
using BuildMind.Application.Features.Planning;
using BuildMind.Infrastructure.CaptainIntegration;
using P = BuildMind.API.Endpoints.Planning.PlanningEndpointModule;

namespace BuildMind.API.Endpoints.Planning;

/// <summary>
/// Survey Plan Intelligence: the customer's location pin (kept without any boundary) and field-by-field review of
/// survey evidence. Additive routes; Development-only profile like the rest of the Captain completion routes.
/// </summary>
public sealed class SurveyIntelligenceEndpointModule : IApiEndpointModule
{
    private const string ReviewNotice = "Reviewed values are your own evidence. They do not confirm the land boundary; confirm the boundary separately.";

    public void MapEndpoints(RouteGroupBuilder apiV1)
    {
        ArgumentNullException.ThrowIfNull(apiV1);
        var project = apiV1.MapGroup("/projects/{projectId}").WithTags("Planning").RequireAuthorization();

        project.MapGet("/location", async (string projectId, HttpContext c, ProjectLocationService locations, CancellationToken t) =>
        {
            NoStore(c);
            if (!P.TryId(projectId, out var pid)) return P.Invalid("projectId");
            return P.Map(await locations.GetAsync(pid, t), View);
        }).WithName("GetProjectLocationPin").Produces(200);
        project.MapPut("/location", async (string projectId, HttpContext c, ProjectLocationService locations, CancellationToken t) =>
        {
            NoStore(c);
            if (!P.TryId(projectId, out var pid)) return P.Invalid("projectId");
            var body = await P.ReadAsync<ProjectLocationHttpRequest>(c, t);
            if (body.Failure is not null) return body.Failure;
            var r = body.Value!;
            if (r.ExpectedVersion is not { } expected || r.Latitude is not { } latitude || r.Longitude is not { } longitude)
                return P.Invalid("request");
            return P.Map(await locations.SaveAsync(pid, expected, latitude, longitude, r.LocalityName, t), View);
        }).WithName("PutProjectLocationPin").Accepts<ProjectLocationHttpRequest>("application/json").Produces(200);

        project.MapGet("/surveys/{surveyId}/location-check", async (string projectId, string surveyId, HttpContext c,
            SurveyLocationService locations, CancellationToken t) =>
        {
            NoStore(c);
            if (!P.TryId(projectId, out var pid) || !P.TryId(surveyId, out var sid)) return P.Invalid("id");
            return P.Map(await locations.GetAsync(pid, sid, t),
                x => new { comparison = x.Comparison, selected = x.Selected, acknowledgement = x.Acknowledgement });
        }).WithName("GetSurveyLocationCheck").Produces(200);

        project.MapGet("/surveys/{surveyId}/pages/{pageNumber}", async (string projectId, string surveyId, int pageNumber,
            HttpContext c, PlanningAccess access, CaptainReadModels files, ISurveyPageRenderer renderer, CancellationToken t) =>
        {
            NoStore(c);
            if (!P.TryId(projectId, out var pid) || !P.TryId(surveyId, out var sid) || pageNumber is < 1 or > 200)
                return P.Invalid("id");
            // Same owner check as the stored-file download; a foreign project or survey is simply not found.
            if ((await access.AuthorizeAsync(pid, t)).Status != PlanningStatus.Success) return Results.NotFound();
            var file = await files.SurveyFileAsync(pid, sid, t);
            if (file is null) return Results.NotFound();
            if (file.Content is null) return Results.Problem(statusCode: 503, title: file.FailureCode ?? "SURVEY_FILE_UNAVAILABLE");
            if (file.MediaType != "application/pdf") return Results.Problem(statusCode: 415, title: "PAGE_PREVIEW_UNSUPPORTED");
            SurveyPageImage? page;
            try { page = await renderer.RenderAsync(file.Content, file.Sha256Hash, pageNumber, t); }
            catch (BuildMind.Application.Abstractions.Errors.DependencyFailureException)
            {
                return Results.Problem(statusCode: 503, title: "PAGE_PREVIEW_UNAVAILABLE");
            }
            if (page is null) return Results.NotFound();
            c.Response.Headers["X-Page-Count"] = page.PageCount.ToString(System.Globalization.CultureInfo.InvariantCulture);
            c.Response.Headers["X-Content-Type-Options"] = "nosniff";
            return Results.File(page.Png, "image/png");
        }).WithName("GetSurveyPageImage").Produces(200, contentType: "image/png");

        project.MapGet("/surveys/{surveyId}/field-reviews", async (string projectId, string surveyId, HttpContext c,
            SurveyFieldReviewService reviews, CancellationToken t) =>
        {
            NoStore(c);
            if (!P.TryId(projectId, out var pid) || !P.TryId(surveyId, out var sid)) return P.Invalid("id");
            return P.Map(await reviews.ListAsync(pid, sid, t), x => new { reviews = x.Reviews });
        }).WithName("ListSurveyFieldReviews").Produces(200);
        project.MapPost("/surveys/{surveyId}/field-reviews", async (string projectId, string surveyId, HttpContext c,
            SurveyFieldReviewService reviews, CancellationToken t) =>
        {
            NoStore(c);
            if (!P.TryId(projectId, out var pid) || !P.TryId(surveyId, out var sid)) return P.Invalid("id");
            var body = await P.ReadAsync<SurveyFieldReviewHttpRequest>(c, t);
            if (body.Failure is not null) return body.Failure;
            var r = body.Value!;
            if (r.ExtractionId is not { } extractionId || r.ExpectedVersion is not { } expected) return P.Invalid("request");
            var decisions = r.Decisions?.Select(d => d is null ? null!
                : new SurveyFieldDecision(d.Key ?? "", d.FieldIndex, d.Action ?? "", d.Value, d.AcknowledgeConflict ?? false)).ToArray();
            var acknowledgement = r.LocationAcknowledgement is { } a ? new LocationAcknowledgement(a.Outcome ?? "", a.Explanation ?? "") : null;
            return P.Map(await reviews.ReviewAsync(pid, sid, extractionId, expected, decisions, acknowledgement, r.Note, t),
                x => new { review = x, notice = ReviewNotice }, created: true);
        }).WithName("ReviewSurveyFields").Accepts<SurveyFieldReviewHttpRequest>("application/json").Produces(201);

        project.MapGet("/surveys/{surveyId}/boundary-draft", async (string projectId, string surveyId, HttpContext c,
            SurveyBoundaryDraftService service, CancellationToken t) =>
        {
            NoStore(c);
            if (!P.TryId(projectId, out var pid) || !P.TryId(surveyId, out var sid)) return P.Invalid("id");
            return P.Map(await service.GetAsync(pid, sid, t), DraftView);
        }).WithName("GetSurveyBoundaryDraft").Produces(200);
        project.MapPut("/surveys/{surveyId}/boundary-draft", async (string projectId, string surveyId, HttpContext c,
            SurveyBoundaryDraftService service, CancellationToken t) =>
        {
            NoStore(c);
            if (!P.TryId(projectId, out var pid) || !P.TryId(surveyId, out var sid)) return P.Invalid("id");
            var body = await P.ReadAsync<SurveyBoundaryDraftHttpRequest>(c, t);
            if (body.Failure is not null) return body.Failure;
            var r = body.Value!;
            if (r.ExtractionId is not { } extractionId || r.ExpectedVersion is not { } expected || r.Draft is not { } draft) return P.Invalid("request");
            return P.Map(await service.SaveAsync(pid, sid, extractionId, expected, draft.GetRawText(), t), DraftView);
        }).WithName("PutSurveyBoundaryDraft").Accepts<SurveyBoundaryDraftHttpRequest>("application/json").Produces(200);
        project.MapDelete("/surveys/{surveyId}/boundary-draft", async (string projectId, string surveyId, int? expectedVersion, HttpContext c,
            SurveyBoundaryDraftService service, CancellationToken t) =>
        {
            NoStore(c);
            if (!P.TryId(projectId, out var pid) || !P.TryId(surveyId, out var sid) || expectedVersion is not { } expected) return P.Invalid("id");
            return P.Map(await service.DiscardAsync(pid, sid, expected, t), DraftView);
        }).WithName("DiscardSurveyBoundaryDraft").Produces(200);

        // Reprocess = a new survey row from a byte-identical copy of the stored original, read by the latest engine.
        // The original document, its extraction and its review history are never touched.
        project.MapPost("/surveys/{surveyId}/reprocess", async (string projectId, string surveyId, HttpContext c, PlanningAccess access,
            CaptainReadModels files, BuildMind.Application.Features.Survey.Services.SurveyUploadService uploads, CancellationToken t) =>
        {
            NoStore(c);
            if (!P.TryId(projectId, out var pid) || !P.TryId(surveyId, out var sid)) return P.Invalid("id");
            if ((await access.AuthorizeAsync(pid, t)).Status != PlanningStatus.Success) return Results.NotFound();
            var all = (await files.SurveysAsync(pid, t)).Items;
            var source = all.FirstOrDefault(s => s.SurveyId == sid);
            if (source is null) return Results.NotFound();
            // A reprocess already queued or running for the same document is returned instead of starting a second one.
            var running = all.FirstOrDefault(s => s.Sha256Hash == source.Sha256Hash && s.Status is "Queued" or "Processing");
            if (running is not null)
                return Results.Json(new { surveyId = running.SurveyId, status = running.Status, reprocessedFrom = sid, alreadyRunning = true }, statusCode: 200);
            var file = await files.SurveyFileAsync(pid, sid, t);
            if (file?.Content is null) return Results.Problem(statusCode: 503, title: file?.FailureCode ?? "SURVEY_FILE_UNAVAILABLE");
            try
            {
                using var stream = new MemoryStream(file.Content, writable: false);
                var created = await uploads.UploadAsync(new(pid, file.OriginalFileName, file.MediaType, file.Content.Length, stream), t);
                return Results.Json(new { surveyId = created.SurveyId, status = created.Status, reprocessedFrom = sid, alreadyRunning = false }, statusCode: 202);
            }
            catch (InvalidDataException)
            {
                return Results.Problem(statusCode: 422, title: "REPROCESS_REFUSED");
            }
        }).WithName("ReprocessSurvey").Produces(202);
    }

    private static object DraftView(SurveyBoundaryDraftView view) => new
    {
        version = view.Version,
        draft = view.Draft is not { } d ? null : (object)new
        {
            extractionId = d.ExtractionId, d.UpdatedAtUtc, content = System.Text.Json.JsonDocument.Parse(d.DraftJson).RootElement.Clone(),
        },
    };

    private static object View(ProjectLocationView view) => new
    {
        pin = view.Pin is not { } p ? null : new
        {
            p.Latitude, p.Longitude, p.LocalityName, p.Version, p.UpdatedAtUtc, source = "UserSelected", verificationStatus = "NotVerified",
        },
    };

    private static void NoStore(HttpContext context) => context.Response.Headers.CacheControl = "no-store";
}

public sealed record ProjectLocationHttpRequest(int? ExpectedVersion, double? Latitude, double? Longitude, string? LocalityName);

public sealed record SurveyBoundaryDraftHttpRequest(Guid? ExtractionId, int? ExpectedVersion, System.Text.Json.JsonElement? Draft);

public sealed record SurveyFieldDecisionHttp(string? Key, int? FieldIndex, string? Action, string? Value, bool? AcknowledgeConflict);

public sealed record LocationAcknowledgementHttp(string? Outcome, string? Explanation);

public sealed record SurveyFieldReviewHttpRequest(Guid? ExtractionId, int? ExpectedVersion, SurveyFieldDecisionHttp?[]? Decisions,
    LocationAcknowledgementHttp? LocationAcknowledgement, string? Note);
