using System.Text.Json;
using System.Text.Json.Serialization;
using BuildMind.API.Errors;
using BuildMind.API.Routing;
using BuildMind.API.Security;
using BuildMind.Application.Abstractions;
using BuildMind.Application.Features.PlanEditor.Contracts;
using BuildMind.Application.Features.PlanEditor.Diagnostics;
using BuildMind.Application.Features.PlanEditor.Editing;
using BuildMind.Application.Features.Planning;
using BuildMind.Application.Features.Projects.Services;
using BuildMind.Application.Features.Survey.Services;
using BuildMind.Infrastructure.CaptainIntegration;
using BuildMind.Infrastructure.CaptainIntegration.Assistant;
using P = BuildMind.API.Endpoints.Planning.PlanningEndpointModule;

namespace BuildMind.API.Endpoints.Planning;

/// <summary>
/// Completes the V3 register routes (05-API-CONTRACTS) not yet mapped by the Captain profile, reusing existing services:
/// survey extraction result (R-13), land validate/confirm (R-16/R-17), generation alternatives/select (R-29/R-30),
/// create plan from an alternative (R-31), edit validation without persistence (R-33), AI edit proposals (R-34; no
/// provider configured, answered truthfully), save a server-validated version (R-35), confirm alias (R-38), report list.
/// Development-only profile; production activation is NOT approved.
/// </summary>
public sealed class V3RouteCompletionEndpointModule : IApiEndpointModule
{
    public void MapEndpoints(RouteGroupBuilder apiV1)
    {
        ArgumentNullException.ThrowIfNull(apiV1);
        // R-06/R-07 GET/PUT /users/me: the existing M1 profile handlers (same authorization). Captain profile only, so
        // the ratified M1 route inventory of the normal host is unchanged.
        var me = apiV1.MapGroup("/users/me").WithTags("Profile").RequireAuthorization();
        me.MapGet("", ProfileEndpointModule.GetAsync).WithName("GetCurrentUserV3");
        me.MapPut("", ProfileEndpointModule.UpdateAsync).WithName("UpdateCurrentUserV3");

        var project =apiV1.MapGroup("/projects/{projectId}").WithTags("Planning").RequireAuthorization();
        project.MapGet("/surveys/{surveyId}/extraction", ExtractionAsync).WithName("GetSurveyExtraction");
        project.MapPost("/surveys/{surveyId}/extraction/reviews", async (string projectId, string surveyId, HttpContext c,
            SurveyReviewService reviews, CancellationToken t) =>
        {
            NoStore(c);
            if (!P.TryId(projectId, out var pid) || !P.TryId(surveyId, out var sid)) return P.Invalid("id");
            var body = await P.ReadAsync<SurveyReviewHttpRequest>(c, t);
            if (body.Failure is not null) return body.Failure;
            var r = body.Value!;
            if (r.ExtractionId is not { } extractionId || r.ExpectedVersion is not { } expected) return P.Invalid("request");
            var decisions = r.Decisions?.Select(d => d is null ? null! : new MeasurementDecision(d.MeasurementIndex ?? -1, d.Action ?? "",
                d.CorrectedValue, d.CorrectedUnit)).ToArray();
            return P.Map(await reviews.ReviewAsync(pid, sid, extractionId, expected, decisions, r.Note, t), x => new
            {
                review = x, notice = "Reviewed values are your own evidence. They do not confirm the land boundary; confirm the boundary separately.",
            }, created: true);
        }).WithName("ReviewSurveyExtraction").Accepts<SurveyReviewHttpRequest>("application/json").Produces(201);
        project.MapGet("/surveys/{surveyId}/extraction/reviews", async (string projectId, string surveyId, HttpContext c, PlanningAccess access,
            ISurveyReviewStore store, CancellationToken t) =>
        {
            NoStore(c);
            if (!P.TryId(projectId, out var pid) || !P.TryId(surveyId, out var sid)) return P.Invalid("id");
            var (status, _, _) = await access.AuthorizeAsync(pid, t);
            if (status != PlanningStatus.Success) return P.Map(new PlanningResult<object>(status), o => o);
            return Results.Ok(new { reviews = await store.ListAsync(pid, sid, t) });
        }).WithName("ListSurveyExtractionReviews");
        project.MapGet("/lifecycle", async (string projectId, HttpContext c, PlanningAccess access, IProjectLifecycleReader lifecycle,
            CancellationToken t) =>
        {
            NoStore(c);
            if (!P.TryId(projectId, out var pid)) return P.Invalid("projectId");
            var (status, _, _) = await access.AuthorizeAsync(pid, t);
            if (status != PlanningStatus.Success) return P.Map(new PlanningResult<object>(status), o => o);
            return Results.Ok(await lifecycle.GetAsync(pid, t));
        }).WithName("GetProjectLifecycle");
        project.MapGet("/land/frame", async (string projectId, HttpContext c, PlanningAccess access, ILandRevisionStore lands, CancellationToken t) =>
        {
            NoStore(c);
            if (!P.TryId(projectId, out var pid)) return P.Invalid("projectId");
            var (status, _, _) = await access.AuthorizeAsync(pid, t);
            if (status != PlanningStatus.Success) return P.Map(new PlanningResult<object>(status), o => o);
            var land = await lands.GetCurrentAsync(pid, t);
            if (land?.FrameJson is not { } frame) return Results.NoContent();
            return Results.Ok(new { landRevisionId = land.Id, land.RevisionNumber, land.GeometryDigest, frameDocument = JsonDocument.Parse(frame).RootElement,
                notice = "Coordinate frame and edges are computed with PROJ from your explicitly stated source CRS; they are not a cadastral survey." });
        }).WithName("GetLandFrame").Produces(200).Produces(204);
        project.MapPost("/land/transform-preview", async (string projectId, HttpContext c, LandService lands, CancellationToken t) =>
        {
            NoStore(c);
            if (!P.TryId(projectId, out var pid)) return P.Invalid("projectId");
            var body = await P.ReadAsync<GeoreferenceHttpInput>(c, t);
            if (body.Failure is not null) return body.Failure;
            return P.Map(await lands.PreviewFrameAsync(pid, PlanningEndpointModule.ToGeoreference(body.Value), t), f => new
            {
                f.Crs, f.Anchor, localExterior = f.LocalExterior, f.GeometryDigest, f.Edges,
                frame = JsonDocument.Parse(f.FrameJson!).RootElement, persisted = false,
            });
        }).WithName("PreviewLandTransformation").Accepts<GeoreferenceHttpInput>("application/json").Produces(200);
        project.MapPost("/land/validate", ValidateLandAsync).WithName("ValidateProjectLand").Accepts<PutLandHttpRequest>("application/json").Produces(200);
        project.MapPost("/land/confirm", P.PutLandAsync).WithName("ConfirmProjectLand").Accepts<PutLandHttpRequest>("application/json").Produces(201);
        project.MapPost("/feasibility/preview", PreviewFeasibilityAsync).WithName("PreviewProjectFeasibility").Accepts<PreviewFeasibilityHttpRequest>("application/json").Produces(200);
        project.MapPost("/feasibility/capacity", CapacityAsync).WithName("ProjectRequirementCapacity").Accepts<PreviewFeasibilityHttpRequest>("application/json").Produces(200);
        project.MapPost("/feasibility/layout-check", LayoutCheckAsync).WithName("ProjectRequirementLayoutCheck").Accepts<PreviewFeasibilityHttpRequest>("application/json").Produces(200);
        project.MapPost("/feasibility", AssessFeasibilityAsync).WithName("AssessProjectFeasibility").Accepts<AssessFeasibilityHttpRequest>(true, "application/json").Produces(200);
        project.MapGet("/generation-jobs/{jobId}/alternatives", AlternativesAsync).WithName("GetGenerationAlternatives");
        project.MapGet("/generation-jobs/{jobId}/compare", CompareAlternativesAsync).WithName("CompareGenerationAlternatives").Produces(200);
        project.MapPost("/generation-jobs/{jobId}/select", SelectAsync).WithName("SelectGenerationAlternative").Accepts<SelectAlternativeHttpRequest>("application/json").Produces(201);
        project.MapPost("/plans", CreatePlanAsync).WithName("CreatePlanFromAlternative").Accepts<SelectAlternativeHttpRequest>("application/json").Produces(201);
        project.MapPost("/plans/manual", CreateManualPlanAsync).WithName("CreateManualPlan").Accepts<CreateManualPlanHttpRequest>("application/json").Produces(201);
        project.MapPost("/plans/{planId}/edits/validate", ValidateEditAsync).WithName("ValidatePlanEdit").Accepts<PlanEditRequestDto>("application/json").Produces(200).RequireCurrentPlan();
        project.MapPost("/plans/{planId}/ai-edit/proposals", AiProposalAsync).WithName("ProposeAiPlanEdit").RequireExpensiveOperationLimit().Accepts<AiProposalHttpRequest>("application/json").Produces(201).RequireCurrentPlan();
        apiV1.MapGet("/assistant/status", AssistantStatusAsync).WithName("AssistantStatus").RequireAuthorization().Produces(200);
        project.MapPost("/plans/{planId}/assistant/turn", AssistantTurnAsync).WithName("AssistantTurn").RequireExpensiveOperationLimit().Accepts<AssistantTurnHttpRequest>("application/json").Produces(200);
        project.MapPost("/plans/{planId}/versions", SaveVersionAsync).WithName("SavePlanVersion").Accepts<SaveVersionHttpRequest>("application/json").Produces(201).RequireCurrentPlan();
        project.MapPost("/plans/{planId}/confirm", PlanLifecycleEndpointModule.ConfirmAsync).WithName("ConfirmPlanV3").Accepts<ConfirmPlanHttpRequest>("application/json").Produces(201).RequireCurrentPlan();
        project.MapGet("/reports", ListReportsAsync).WithName("ListReports");

        var projectLifecycle = apiV1.MapGroup("/projects/{projectId}").WithTags("Projects").RequireAuthorization();
        projectLifecycle.MapPost("/archive", ArchiveProjectAsync).WithName("ArchiveProject").Accepts<ProjectLifecycleRevisionHttpRequest>("application/json").Produces(200);
        projectLifecycle.MapPost("/restore", RestoreProjectAsync).WithName("RestoreProject").Accepts<ProjectLifecycleRevisionHttpRequest>("application/json").Produces(200);
        projectLifecycle.MapPost("/transfer-ownership", TransferOwnershipAsync).WithName("TransferProjectOwnership").Accepts<TransferProjectOwnershipHttpRequest>("application/json").Produces(200);
    }

    private const string ExtractionNotice =
        "Extracted survey values are unverified evidence for your review. They are not a legal survey, do not establish " +
        "boundary validity and are never used without your explicit confirmation of the land boundary.";

    private static async Task<IResult> ExtractionAsync(string projectId, string surveyId, HttpContext context, ICurrentUser user,
        SurveyStatusService surveys, ISurveyExtractionReader extractions, CancellationToken token)
    {
        NoStore(context);
        if (!P.TryId(projectId, out var project) || !P.TryId(surveyId, out var survey)) return P.Invalid("id");
        if (user.UserId is null) return Problem(401, "UNAUTHENTICATED");
        // Ownership and existence through the existing M2 status service (missing and unauthorized → 404).
        var status = await surveys.GetAsync(project, survey, token);
        if (status is null) return Problem(404, "NOT_FOUND");
        var extraction = await extractions.GetAsync(project, survey, token);
        using var evidence = extraction is null ? null : JsonDocument.Parse(extraction.ExtractionJson);
        return Results.Ok(new
        {
            surveyId = survey, processingStatus = status.Status, status.FailureCode,
            extraction = extraction is null ? null : new
            {
                extraction.ExtractionId, outcome = extraction.Outcome, extraction.Method, extraction.CreatedAtUtc,
                evidence = evidence!.RootElement.Clone(),
            },
            notice = ExtractionNotice,
        });
    }

    private static async Task<IResult> ValidateLandAsync(string projectId, HttpContext context, LandService lands, CancellationToken token)
    {
        NoStore(context);
        if (!P.TryId(projectId, out var project)) return P.Invalid("projectId");
        var body = await P.ReadAsync<PutLandHttpRequest>(context, token);
        if (body.Failure is not null) return body.Failure;
        var exterior = body.Value!.Exterior?.Select(p => p is null ? null! : new CoordinatePointDto { X = p.X, Y = p.Y }).ToArray();
        var result = await lands.ValidateAsync(project, exterior, token);
        return P.Map(result, check => new { check.Valid, check.Code, check.AreaM2, check.EdgeCount, persisted = false });
    }

    private static async Task<IResult> PreviewFeasibilityAsync(string projectId, HttpContext context, GenerationService generation,
        CancellationToken token)
    {
        NoStore(context);
        if (!P.TryId(projectId, out var project)) return P.Invalid("projectId");
        var body = await P.ReadAsync<PreviewFeasibilityHttpRequest>(context, token);
        if (body.Failure is not null) return body.Failure;
        var request = body.Value!;
        if (request.FloorCount is not > 0 || string.IsNullOrWhiteSpace(request.CatalogueVersion)) return P.Invalid("requirements");
        var result = await generation.PreviewFeasibilityAsync(project, new PreviewFeasibilityCommand(request.FloorCount.Value,
            request.CatalogueVersion!, request.Rooms?.Select(r => new PreviewRoomCount(r.RoomType ?? "", r.Count)).ToArray(),
            request.AdditionalSpaces), token);
        return P.Map(result, f => new
        {
            f.SchemaVersion, f.ProjectId, f.LandRevisionId, f.RequirementsRevisionId, f.Status,
            f.LandAreaM2, f.BuildableAreaM2, f.RequiredAreaM2, f.BuildableFootprint,
            f.RegulatoryEvidenceStatus, f.RuleSetVersion, f.FeasibilityPolicyVersion,
            diagnostics = f.Diagnostics.Select(d => new { d.Code, d.Severity, d.Message }),
            persisted = false,
            notice = "What-if estimate of an unsaved selection: nothing was saved. Geometric area check only; not an architectural plan or legal approval.",
        });
    }

    private static async Task<IResult> CapacityAsync(string projectId, HttpContext context, GenerationService generation,
        CancellationToken token)
    {
        NoStore(context);
        if (!P.TryId(projectId, out var project)) return P.Invalid("projectId");
        var body = await P.ReadAsync<PreviewFeasibilityHttpRequest>(context, token);
        if (body.Failure is not null) return body.Failure;
        var request = body.Value!;
        if (request.FloorCount is not > 0 || string.IsNullOrWhiteSpace(request.CatalogueVersion)) return P.Invalid("requirements");
        var result = await generation.CapacityAsync(project, new CapacityCommand(request.FloorCount.Value, request.CatalogueVersion!,
            request.Rooms?.Select(r => new PreviewRoomCount(r.RoomType ?? "", r.Count)).ToArray(), request.AdditionalSpaces), token);
        return P.Map(result, c => new
        {
            c.Status, c.FloorCount, c.LandAreaM2, c.BuildableAreaM2, c.RequiredAreaM2, c.RequiredTotalM2, c.AvailableTotalM2,
            c.RemainingAreaM2, c.LimitingFloor, c.RegulatoryEvidenceStatus, c.RuleSetVersion, c.SyntheticConstraints, c.PolicyLabel,
            c.LandMeasurementBasis,
            landMeasurementEstimated = LandMeasurementBasis.IsEstimated(c.LandMeasurementBasis),
            c.Rooms, c.Spaces, c.Floors, c.Dependencies, c.UnsupportedRoomTypes, c.Alternatives,
            persisted = false,
            notice = "What-if capacity of an unsaved selection on your confirmed land. Preliminary planning estimate using synthetic development "
                + "constraints, not official regulations, a verified measurement or an architectural plan.",
        });
    }

    private static async Task<IResult> LayoutCheckAsync(string projectId, HttpContext context, GenerationService generation,
        CancellationToken token)
    {
        NoStore(context);
        if (!P.TryId(projectId, out var project)) return P.Invalid("projectId");
        var body = await P.ReadAsync<PreviewFeasibilityHttpRequest>(context, token);
        if (body.Failure is not null) return body.Failure;
        var request = body.Value!;
        if (request.FloorCount is not > 0 || string.IsNullOrWhiteSpace(request.CatalogueVersion)) return P.Invalid("requirements");
        var result = await generation.LayoutCheckAsync(project, new CapacityCommand(request.FloorCount.Value, request.CatalogueVersion!,
            request.Rooms?.Select(r => new PreviewRoomCount(r.RoomType ?? "", r.Count)).ToArray(), request.AdditionalSpaces), token);
        return P.Map(result, c => new { c.Geometry, c.Layouts, c.ReasonCode, c.Alternatives, persisted = false });
    }

    private static async Task<IResult> AssessFeasibilityAsync(string projectId, HttpContext context, GenerationService generation,
        CancellationToken token)
    {
        NoStore(context);
        if (!P.TryId(projectId, out var project)) return P.Invalid("projectId");
        AssessFeasibilityHttpRequest request = new(null, null);
        if (context.Request.ContentLength is > 0 || context.Request.HasJsonContentType())
        {
            var body = await P.ReadAsync<AssessFeasibilityHttpRequest>(context, token);
            if (body.Failure is not null) return body.Failure;
            request = body.Value!;
        }
        var result = await generation.AssessFeasibilityAsync(project,
            new AssessFeasibilityCommand(request.ExpectedLandRevisionId, request.ExpectedRequirementsRevisionId), token);
        return P.Map(result, f => new
        {
            f.SchemaVersion, f.ProjectId, f.LandRevisionId, f.RequirementsRevisionId, f.Status,
            f.LandAreaM2, f.BuildableAreaM2, f.RequiredAreaM2, f.BuildableFootprint,
            f.RegulatoryEvidenceStatus, f.RuleSetVersion, f.FeasibilityPolicyVersion,
            diagnostics = f.Diagnostics.Select(d => new { d.Code, d.Severity, d.Message }),
            persisted = false,
            notice = "Pre-design area feasibility estimate using current land, requirements, and configured setbacks; not an architectural plan or legal approval.",
        });
    }

    private static async Task<IResult> AlternativesAsync(string projectId, string jobId, HttpContext context, GenerationService generation,
        CancellationToken token)
    {
        NoStore(context);
        if (!P.TryId(projectId, out var project) || !P.TryId(jobId, out var job)) return P.Invalid("id");
        // The job view already carries the ranked alternatives ("candidates") with their validation and notice.
        return P.Map(await generation.GetAsync(project, job, token), P.Job);
    }

    private static async Task<IResult> CompareAlternativesAsync(string projectId, string jobId, HttpContext context,
        GenerationService generation, CancellationToken token)
    {
        NoStore(context);
        if (!P.TryId(projectId, out var project) || !P.TryId(jobId, out var job)) return P.Invalid("id");
        return P.Map(await generation.CompareAlternativesAsync(project, job, token), c => new
        {
            c.SchemaVersion,
            c.JobId,
            c.ProjectId,
            c.LandRevisionId,
            c.RequirementsRevisionId,
            c.Alternatives,
            notice = "Read-only geometric comparison of candidate alternatives; not a regulatory approval.",
        });
    }

    private static Task<IResult> SelectAsync(string projectId, string jobId, HttpContext context, PlanSaveService plans,
        CancellationToken token) => SaveSelectedAsync(projectId, jobId, context, plans, token);

    private static Task<IResult> CreatePlanAsync(string projectId, HttpContext context, PlanSaveService plans, CancellationToken token) =>
        SaveSelectedAsync(projectId, null, context, plans, token);

    private static async Task<IResult> CreateManualPlanAsync(string projectId, HttpContext context, PlanSaveService plans,
        CancellationToken token)
    {
        NoStore(context);
        if (!P.TryId(projectId, out var project)) return P.Invalid("projectId");
        if (!context.Request.HasJsonContentType()) return Problem(415, "UNSUPPORTED_MEDIA_TYPE");
        CreateManualPlanHttpRequest? request;
        try { request = await context.Request.ReadFromJsonAsync<CreateManualPlanHttpRequest>(PlanEditorJson.StrictOptions, token); }
        catch (Exception e) when (e is JsonException or NotSupportedException) { return P.Invalid("request"); }
        if (request is null || request.Geometry is null) return P.Invalid("geometry");
        var result = await plans.CreateManualPlanAsync(project, new CreateManualPlanCommand(request.Geometry, request.ChangeSummary), token);
        return P.Map(result, P.Revision, created: true);
    }

    private static async Task<IResult> SaveSelectedAsync(string projectId, string? routeJobId, HttpContext context,
        PlanSaveService plans, CancellationToken token)
    {
        NoStore(context);
        if (!P.TryId(projectId, out var project)) return P.Invalid("projectId");
        var body = await P.ReadAsync<SelectAlternativeHttpRequest>(context, token);
        if (body.Failure is not null) return body.Failure;
        var request = body.Value!;
        Guid job;
        if (routeJobId is not null)
        {
            if (!P.TryId(routeJobId, out job)) return P.Invalid("jobId");
            if (request.JobId is { } bodyJob && bodyJob != job) return P.Invalid("jobId");
        }
        else if (request.JobId is not { } bodyJob || bodyJob == Guid.Empty) return P.Invalid("jobId");
        else job = bodyJob;
        if (request.AlternativeId is not { } alternative || alternative == Guid.Empty) return P.Invalid("alternativeId");
        var result = await plans.SaveCandidateAsync(project, job, alternative, new SaveCandidateCommand(request.ChangeSummary), token);
        return P.Map(result, P.Revision, created: true);
    }

    private static async Task<IResult> ValidateEditAsync(string projectId, string planId, HttpContext context, PlanVersionService versions,
        CancellationToken token)
    {
        NoStore(context);
        if (!P.TryId(projectId, out var project) || !P.TryId(planId, out var plan)) return P.Invalid("id");
        var body = await ReadEditAsync(context, token);
        if (body.Failure is not null) return body.Failure;
        var result = await versions.ValidateEditAsync(project, plan, body.Value!, token);
        return P.Map(result, r => new
        {
            editStatus = r.Status, candidateGeometry = r.CandidateGeometry, r.GeometryHash, persisted = false,
            validation = r.Validation is null ? null : new
            {
                r.Validation.GeometryValid, r.Validation.RequirementsMatch, r.Validation.ValidatorVersion,
                diagnostics = r.Validation.Diagnostics.Select(d => new { d.Code, d.Severity, d.Message }),
            },
            editDiagnostics = r.EditDiagnostics,
            notice = "Validation only: nothing was saved. Use POST …/versions or the candidate workflow to save.",
        });
    }

    private static async Task<IResult> SaveVersionAsync(string projectId, string planId, HttpContext context, PlanVersionService versions,
        CancellationToken token)
    {
        NoStore(context);
        if (!P.TryId(projectId, out var project) || !P.TryId(planId, out var plan)) return P.Invalid("id");
        if (!context.Request.HasJsonContentType()) return Problem(415, "UNSUPPORTED_MEDIA_TYPE");
        SaveVersionHttpRequest? request;
        try { request = await context.Request.ReadFromJsonAsync<SaveVersionHttpRequest>(PlanEditorJson.StrictOptions, token); }
        catch (Exception e) when (e is JsonException or NotSupportedException) { return P.Invalid("request"); }
        if (request is null || request.ExpectedBaseRevisionId is not { } baseRevision) return P.Invalid("request");
        var result = await versions.SaveVersionAsync(project, plan, new SaveVersionCommand(baseRevision, request.Geometry, request.ChangeSummary), token);
        return P.Map(result, P.Revision, created: true);
    }

    private static async Task<IResult> AiProposalAsync(string projectId, string planId, HttpContext context, ICurrentUser user,
        AiEditOrchestrationService orchestration, IConfiguration configuration, AiProposalRejectionContext rejection, CancellationToken token)
    {
        var provider = configuration["CaptainIntegration:AiEdit:Provider"];
        var source = provider switch { "openai-compatible" => "LLM:" + (configuration["CaptainIntegration:AiEdit:Model"] ?? "unknown"), "rule-based-local" => "RULE_BASED_LOCAL", _ => "NONE" };
        NoStore(context);
        if (!P.TryId(projectId, out var project) || !P.TryId(planId, out var plan)) return P.Invalid("id");
        if (user.UserId is not { } actor) return Problem(401, "UNAUTHENTICATED");
        var body = await P.ReadAsync<AiProposalHttpRequest>(context, token);
        if (body.Failure is not null) return body.Failure;
        var request = body.Value!;
        if (request.ExpectedBaseRevisionId is not { } baseRevision || string.IsNullOrWhiteSpace(request.Instruction)
            || request.Instruction.Length > 2000)
            return P.Invalid("request");
        var result = await orchestration.PreviewAsync(new AiEditPreviewCommand(project, plan, baseRevision, request.Instruction,
            context.TraceIdentifier), actor, token);
        return MapAiResult(result, source, rejection);
    }

    private static IResult MapAiResult(AiEditOrchestrationResult result, string source, AiProposalRejectionContext rejection, string? explanation = null)
    {
        return result.Status switch
        {
            AiEditOrchestrationStatus.ProposalUnavailable => Problem(503, source == "NONE" ? "AI_PROVIDER_NOT_CONFIGURED" : "AI_PROVIDER_UNAVAILABLE"),
            AiEditOrchestrationStatus.Unauthorized or AiEditOrchestrationStatus.RevisionNotFound => Problem(404, "NOT_FOUND"),
            AiEditOrchestrationStatus.StaleBaseRevision or AiEditOrchestrationStatus.StaleInputs => Problem(409, "STALE_BASE_REVISION"),
            AiEditOrchestrationStatus.InvalidRequest => Problem(400, "VALIDATION_FAILED"),
            AiEditOrchestrationStatus.DependencyTimeout => Problem(504, "DEPENDENCY_TIMEOUT"),
            AiEditOrchestrationStatus.DependencyUnavailable or AiEditOrchestrationStatus.ValidationUnavailable => Problem(503, "DEPENDENCY_UNAVAILABLE"),
            // The proposal became a server-validated candidate; nothing is applied until the customer applies it via
            // POST …/candidates/{candidateId}/apply. The source is the local rule-based parser, not an AI model.
            AiEditOrchestrationStatus.CandidateCreated => Results.Json(new
            {
                candidate = result.Candidate, proposalSource = source, applied = false, proposedCommand = rejection.Proposed,
                notice = source.StartsWith("LLM:", StringComparison.Ordinal)
                    ? "Proposal from a language model, checked by the server. Review, then apply or reject it."
                    : "Proposal from the local rule-based instruction parser (not an AI model). Review, then apply or reject it.",
            }, statusCode: 201),
            // The Captain port's specific reason (recorded in the request scope); M3 reports every rejection generically.
            AiEditOrchestrationStatus.ProposalRejected when rejection.Code == "STALE_BASE_REVISION" => Problem(409, "STALE_BASE_REVISION"),
            AiEditOrchestrationStatus.ProposalRejected => ReasonedProblem(rejection.Code ?? result.Diagnostic?.Code ?? "INSTRUCTION_NOT_SUPPORTED",
                rejection.Reasons, null, source, explanation),
            // The proposal was turned into a command but the server rejected the resulting geometry: report what was
            // proposed (type/target/bounded payload) so the caller can explain it; nothing was stored.
            // The planner's own reason (for example OPENING_NO_LONGER_FITS_WALL) replaces the generic dependency code.
            _ when rejection.Proposed is { } proposed => ReasonedProblem(
                ReasonFilter.Safe((result.EditDiagnostics ?? []).Select(d => (d.Code, d.Message))) is { Count: > 0 } planner
                    ? planner[0].Code : result.Diagnostic?.Code ?? PlanEditorErrorCodes.InvalidEditCommand,
                ReasonFilter.Safe((result.EditDiagnostics ?? []).Select(d => (d.Code, d.Message))), proposed, source, explanation),
            _ => Problem(422, result.Diagnostic?.Code ?? PlanEditorErrorCodes.InvalidEditCommand),
        };
    }

    /// <summary>
    /// One turn of the conversational Design Assistant. The language model only interprets the message; a proposal still goes through
    /// the existing orchestration (rule engine, geometry validation, stored UNAPPLIED candidate). Provider trouble answers with
    /// kind "fallback" so the client can say so and use the rule-based parser.
    /// </summary>
    private static async Task<IResult> AssistantTurnAsync(string projectId, string planId, HttpContext context, ICurrentUser user,
        AssistantTurnService assistant, AiEditOrchestrationService orchestration, AiProposalRejectionContext rejection, CancellationToken token)
    {
        NoStore(context);
        if (!P.TryId(projectId, out var project) || !P.TryId(planId, out var plan)) return P.Invalid("id");
        if (user.UserId is not { } actor) return Problem(401, "UNAUTHENTICATED");
        var body = await P.ReadAsync<AssistantTurnHttpRequest>(context, token);
        if (body.Failure is not null) return body.Failure;
        var request = body.Value!;
        var history = (request.History ?? []).Where(h => h?.Text is not null && (h.Role == "user" || h.Role == "assistant")).TakeLast(12)
            .Select(h => new AssistantTurnMessage(h.Role!, h.Text!)).ToArray();
        var turnRequest = new AssistantTurnRequest(request.ExpectedBaseRevisionId, request.Message, request.SelectedRoomId, history, request.CandidateId, request.Language, request.ReadOnly);
        var turn = await assistant.TurnAsync(project, plan, actor,
            turnRequest, token);
        switch (turn.Kind)
        {
            case AssistantTurnKind.Invalid: return P.Invalid("request");
            case AssistantTurnKind.NotFound: return Problem(404, "NOT_FOUND");
            case AssistantTurnKind.Stale: return Problem(409, "STALE_BASE_REVISION");
            case AssistantTurnKind.Fallback:
                return Results.Json(new
                {
                    kind = "fallback", mode = "rule-based", reason = turn.FallbackReason,
                    notice = "The AI language service is not available, so the local rule-based parser is being used.",
                });
        }

        var outcome = turn.Outcome!;
        var source = "LLM:" + turn.Model;
        if (turn.Kind == AssistantTurnKind.Reply)
            return Results.Json(new
            {
                kind = "reply", intent = outcome.Kind.ToString().ToLowerInvariant(), reply = outcome.Reply,
                options = outcome.Options.Select(o => new { label = o.Label, send = o.Send }), mode = "llm", model = turn.Model, tokens = turn.Tokens,
            });

        var result = await orchestration.PreviewAsync(new AiEditPreviewCommand(project, plan, request.ExpectedBaseRevisionId!.Value,
            outcome.Instruction!, context.TraceIdentifier), actor, token);
        if (result.Status != AiEditOrchestrationStatus.CandidateCreated)
        {
            // The planner is the authority: its refusal is reported as it is, and the model only explains it in the customer's language.
            string? explanation = null;
            if (RefusalOf(result, rejection) is { } refusal)
                explanation = await assistant.ExplainRefusalAsync(project, plan, actor, turnRequest, refusal.Code, refusal.Reasons, token);
            return MapAiResult(result, source, rejection, explanation);
        }
        return Results.Json(new
        {
            kind = "proposal", reply = outcome.Reply, roomName = outcome.RoomName, candidate = result.Candidate, proposalSource = source,
            applied = false, proposedCommand = rejection.Proposed, canonicalInstruction = outcome.Instruction, mode = "llm", model = turn.Model,
            tokens = turn.Tokens,
            notice = "Understood by a language model; the change itself was produced and checked by the BuildMind planner. Review, then apply or reject it.",
        }, statusCode: 201);
    }

    private static (string Code, IReadOnlyList<(string Code, string Message)> Reasons)? RefusalOf(AiEditOrchestrationResult result,
        AiProposalRejectionContext rejection)
    {
        if (result.Status == AiEditOrchestrationStatus.ProposalRejected && rejection.Code != "STALE_BASE_REVISION")
            return (rejection.Code ?? result.Diagnostic?.Code ?? "INSTRUCTION_NOT_SUPPORTED", rejection.Reasons);
        if (rejection.Proposed is not null && result.Status is not (AiEditOrchestrationStatus.ProposalUnavailable or AiEditOrchestrationStatus.Unauthorized
            or AiEditOrchestrationStatus.RevisionNotFound or AiEditOrchestrationStatus.StaleBaseRevision or AiEditOrchestrationStatus.StaleInputs
            or AiEditOrchestrationStatus.InvalidRequest or AiEditOrchestrationStatus.DependencyTimeout or AiEditOrchestrationStatus.DependencyUnavailable
            or AiEditOrchestrationStatus.ValidationUnavailable or AiEditOrchestrationStatus.CandidateCreated or AiEditOrchestrationStatus.ProposalRejected))
        {
            var planner = ReasonFilter.Safe((result.EditDiagnostics ?? []).Select(d => (d.Code, d.Message)));
            return (planner.Count > 0 ? planner[0].Code : result.Diagnostic?.Code ?? PlanEditorErrorCodes.InvalidEditCommand, planner);
        }
        return null;
    }

    /// <summary>Is the language model usable right now? Codes only: never configuration values or the key.</summary>
    private static async Task<IResult> AssistantStatusAsync(HttpContext context, ICurrentUser user, AssistantLlmClient llm, CancellationToken token)
    {
        NoStore(context);
        if (user.UserId is null) return Problem(401, "UNAUTHENTICATED");
        var status = await llm.CheckAsync(token);
        var ready = status == AssistantLlmStatus.Ok;
        return Results.Json(new
        {
            available = ready, mode = ready ? "llm" : "rule-based", model = ready ? llm.Model : null,
            reason = ready ? null : status switch
            {
                AssistantLlmStatus.NotConfigured => "AI_NOT_CONFIGURED", AssistantLlmStatus.RateLimited => "AI_RATE_LIMITED",
                AssistantLlmStatus.Timeout => "AI_TIMEOUT", AssistantLlmStatus.AuthFailed => "AI_AUTH_FAILED", _ => "AI_UNAVAILABLE",
            },
        });
    }

    private static async Task<IResult> ListReportsAsync(string projectId, HttpContext context, PlanningAccess access, IReportCatalog reports,
        CancellationToken token)
    {
        NoStore(context);
        if (!P.TryId(projectId, out var project)) return P.Invalid("projectId");
        var (status, _, _) = await access.AuthorizeAsync(project, token);
        if (status != PlanningStatus.Success) return P.Map(new PlanningResult<object>(status), o => o);
        return Results.Ok(new { reports = await reports.ListAsync(project, 100, token) });
    }

    private static async Task<IResult> ArchiveProjectAsync(string projectId, HttpContext context, ProjectService projects, CancellationToken token)
    {
        NoStore(context);
        if (!P.TryId(projectId, out var pid)) return P.Invalid("projectId");
        var body = await P.ReadAsync<ProjectLifecycleRevisionHttpRequest>(context, token);
        if (body.Failure is not null) return body.Failure;
        if (body.Value!.Revision is not { } rev) return P.Invalid("revision");
        return MapProjectResult(await projects.ArchiveAsync(pid, rev, token));
    }

    private static async Task<IResult> RestoreProjectAsync(string projectId, HttpContext context, ProjectService projects, CancellationToken token)
    {
        NoStore(context);
        if (!P.TryId(projectId, out var pid)) return P.Invalid("projectId");
        var body = await P.ReadAsync<ProjectLifecycleRevisionHttpRequest>(context, token);
        if (body.Failure is not null) return body.Failure;
        if (body.Value!.Revision is not { } rev) return P.Invalid("revision");
        return MapProjectResult(await projects.RestoreAsync(pid, rev, token));
    }

    private static async Task<IResult> TransferOwnershipAsync(string projectId, HttpContext context, ProjectService projects, CancellationToken token)
    {
        NoStore(context);
        if (!P.TryId(projectId, out var pid)) return P.Invalid("projectId");
        var body = await P.ReadAsync<TransferProjectOwnershipHttpRequest>(context, token);
        if (body.Failure is not null) return body.Failure;
        if (body.Value!.NewOwnerId is not { } owner || body.Value.Revision is not { } rev) return P.Invalid("request");
        return MapProjectResult(await projects.TransferOwnershipAsync(pid, owner, rev, token));
    }

    private static IResult MapProjectResult<T>(ProjectOperationResult<T> result) where T : class => result.Status switch
    {
        ProjectOperationStatus.Success => Results.Ok(result.Value),
        ProjectOperationStatus.Unauthenticated => Problem(401, "UNAUTHENTICATED"),
        ProjectOperationStatus.ValidationFailed => Problem(422, "VALIDATION_FAILED"),
        ProjectOperationStatus.NotFound => Problem(404, "NOT_FOUND"),
        ProjectOperationStatus.RevisionConflict => Problem(409, "CONFLICT"),
        _ => Problem(500, "INTERNAL_ERROR"),
    };

    private static async Task<(PlanEditRequestDto? Value, IResult? Failure)> ReadEditAsync(HttpContext context, CancellationToken token)
    {
        if (!context.Request.HasJsonContentType()) return (null, Problem(415, "UNSUPPORTED_MEDIA_TYPE"));
        try
        {
            var value = await context.Request.ReadFromJsonAsync<PlanEditRequestDto>(PlanEditorJson.StrictOptions, token);
            return value is null ? (null, P.Invalid("request")) : (value, null);
        }
        catch (Exception e) when (e is JsonException or NotSupportedException) { return (null, P.Invalid("request")); }
    }

    private static void NoStore(HttpContext context) => context.Response.Headers.CacheControl = "no-store";

    /// <summary>422 with the stable code plus the plain-language reasons the parser or planner gave, so the UI can explain them.</summary>
    private static IResult ReasonedProblem(string code, IReadOnlyList<(string Code, string Message)> reasons, ProposedCommandSummary? proposed, string source,
        string? explanation = null)
    {
        var extensions = new Dictionary<string, object?>
        {
            [ProblemDetailsDefaults.CodeExtension] = code,
            ["reasons"] = reasons.Select(r => new { code = r.Code, message = r.Message }).ToArray(),
            ["proposalSource"] = source,
        };
        if (proposed is not null) extensions["proposedCommand"] = proposed;
        if (!string.IsNullOrWhiteSpace(explanation)) extensions["explanation"] = explanation;
        return Results.Problem(statusCode: 422, type: ProblemDetailsDefaults.GetTypeForCode(code), extensions: extensions);
    }

    private static IResult Problem(int status, string code) => Results.Problem(statusCode: status,
        type: ProblemDetailsDefaults.GetTypeForCode(code),
        extensions: new Dictionary<string, object?> { [ProblemDetailsDefaults.CodeExtension] = code });
}

public sealed record AssessFeasibilityHttpRequest(Guid? ExpectedLandRevisionId, Guid? ExpectedRequirementsRevisionId);
public sealed record PreviewRoomHttp([property: JsonPropertyName("roomType")] string? RoomType, [property: JsonPropertyName("count")] int Count);
public sealed record PreviewFeasibilityHttpRequest(
    [property: JsonPropertyName("floorCount")] int? FloorCount,
    [property: JsonPropertyName("catalogueVersion")] string? CatalogueVersion,
    [property: JsonPropertyName("rooms")] IReadOnlyList<PreviewRoomHttp>? Rooms,
    [property: JsonPropertyName("additionalSpaces")] IReadOnlyList<string>? AdditionalSpaces);
public sealed record SelectAlternativeHttpRequest(Guid? JobId, Guid? AlternativeId, string? ChangeSummary);
public sealed record CreateManualPlanHttpRequest(
    [property: JsonPropertyName("geometry")] PlanGeometryDto? Geometry,
    [property: JsonPropertyName("changeSummary")] string? ChangeSummary);
/// <remarks>Read with the M3 strict (case-sensitive) options, so names are explicit.</remarks>
public sealed record SaveVersionHttpRequest(
    [property: JsonPropertyName("expectedBaseRevisionId")] Guid? ExpectedBaseRevisionId,
    [property: JsonPropertyName("geometry")] PlanGeometryDto? Geometry,
    [property: JsonPropertyName("changeSummary")] string? ChangeSummary);
public sealed record AiProposalHttpRequest(Guid? ExpectedBaseRevisionId, string? Instruction);

public sealed record AssistantTurnHttpRequest(Guid? ExpectedBaseRevisionId, string? Message, Guid? SelectedRoomId,
    List<AssistantHistoryHttpItem>? History, Guid? CandidateId = null,
    string? Language = null, bool ReadOnly = false);

public sealed record AssistantHistoryHttpItem(string? Role, string? Text);
public sealed record SurveyReviewHttpRequest(Guid? ExtractionId, int? ExpectedVersion, MeasurementDecisionHttp?[]? Decisions, string? Note);
public sealed record MeasurementDecisionHttp(int? MeasurementIndex, string? Action, double? CorrectedValue, string? CorrectedUnit);
public sealed record ProjectLifecycleRevisionHttpRequest(long? Revision);
public sealed record TransferProjectOwnershipHttpRequest(Guid? NewOwnerId, long? Revision);
