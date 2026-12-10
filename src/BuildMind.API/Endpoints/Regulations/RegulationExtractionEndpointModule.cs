using BuildMind.API.Endpoints.Administration;
using BuildMind.API.Routing;
using BuildMind.Application.Abstractions;
using BuildMind.Application.Abstractions.Errors;
using BuildMind.Application.Abstractions.Regulations;
using BuildMind.Application.Features.Administration;
using P = BuildMind.API.Endpoints.Planning.PlanningEndpointModule;

namespace BuildMind.API.Endpoints.Regulations;

/// <summary>
/// Admin and delegated-staff endpoints for Phase 3 structured regulation candidate extraction and expert review.
/// Candidates remain PENDING_REVIEW until verified and published through the existing admin proposal workflow.
/// </summary>
public sealed class RegulationExtractionEndpointModule : IApiEndpointModule
{
    public void MapEndpoints(RouteGroupBuilder apiV1)
    {
        ArgumentNullException.ThrowIfNull(apiV1);

        var admin = apiV1.MapGroup("/admin/regulations").WithTags("Admin").RequireAuthorization();
        admin.MapGet("/documents", ListDocumentsAsync).Produces(200);
        admin.MapPost("/extractions", StartExtractionAsync).Accepts<StartExtractionHttpRequest>("application/json").Produces(201);
        admin.MapGet("/extractions", ListExtractionsAsync).Produces(200);
        admin.MapGet("/extractions/{jobId}", GetExtractionAsync);
        admin.MapPost("/extractions/{jobId}/retry", RetryExtractionAsync).Produces(201);
        admin.MapGet("/extractions/{jobId}/review-package", ExportReviewPackageAsync).Produces(200);
        admin.MapGet("/rule-candidates", AdminListCandidatesAsync);
        admin.MapGet("/rule-candidates/{candidateId}", AdminGetCandidateAsync);
        admin.MapPatch("/rule-candidates/{candidateId}", CorrectCandidateAsync).Accepts<CorrectCandidateHttpRequest>("application/json").Produces(200);
        admin.MapPost("/rule-candidates/{candidateId}/verify", VerifyCandidateAsync).Accepts<VerifyCandidateHttpRequest>("application/json").Produces(200);
        admin.MapPost("/rule-candidates/{candidateId}/reject", RejectCandidateAsync).Accepts<RejectCandidateHttpRequest>("application/json").Produces(200);
        admin.MapPost("/rule-candidates/{candidateId}/publish-proposal", SubmitPublicationAsync).Accepts<SubmitPublicationHttpRequest>("application/json").Produces(201);

        var staff = apiV1.MapGroup("/staff/regulations").WithTags("Staff").RequireAuthorization();
        staff.MapGet("/rule-candidates", StaffListCandidatesAsync);
        staff.MapGet("/rule-candidates/{candidateId}", StaffGetCandidateAsync);
    }

    private static Task<IResult> StartExtractionAsync(HttpContext c, ICurrentUser u, IPrincipalDirectory d,
        IRegulationRuleCandidateAdministration s, CancellationToken t) =>
        AdministrationEndpointModule.AsAdmin(c, u, d, t, async p =>
        {
            var body = await P.ReadAsync<StartExtractionHttpRequest>(c, t);
            if (body.Failure is not null) return body.Failure;
            var req = body.Value!;
            if (string.IsNullOrWhiteSpace(req.DocumentId)) return P.Invalid("documentId");
            var res = await s.StartExtractionAsync(p.UserId, req.DocumentId.Trim(), req.MaxCandidates ?? 500, t);
            return Map(res, x => new { job = x.Job, candidates = x.Candidates }, created: true);
        });

    private static Task<IResult> ListDocumentsAsync(HttpContext c, ICurrentUser u, IPrincipalDirectory d,
        IRegulationExtractionClient client, CancellationToken t) =>
        AdministrationEndpointModule.AsAdmin(c, u, d, t, async _ =>
        {
            try
            {
                return Results.Ok(await client.ListDocumentsAsync(t));
            }
            catch (DependencyFailureException)
            {
                return AdministrationEndpointModule.Problem(503, "REGULATION_PROVIDER_UNAVAILABLE");
            }
        });

    private static Task<IResult> ListExtractionsAsync(HttpContext c, ICurrentUser u, IPrincipalDirectory d,
        IRegulationRuleCandidateAdministration s, int? page, int? pageSize, CancellationToken t) =>
        AdministrationEndpointModule.AsAdmin(c, u, d, t, async _ =>
            Results.Ok(new { jobs = await s.ListExtractionJobsAsync(page ?? 1, pageSize ?? 50, t) }));

    private static Task<IResult> RetryExtractionAsync(string jobId, HttpContext c, ICurrentUser u, IPrincipalDirectory d,
        IRegulationRuleCandidateAdministration s, CancellationToken t) =>
        AdministrationEndpointModule.AsAdmin(c, u, d, t, async p => !P.TryId(jobId, out var id) ? P.Invalid("jobId")
            : Map(await s.RetryExtractionJobAsync(p.UserId, id, 500, t), x => new { job = x.Job, candidates = x.Candidates }, created: true));

    private static Task<IResult> ExportReviewPackageAsync(string jobId, HttpContext c, ICurrentUser u, IPrincipalDirectory d,
        IRegulationRuleCandidateAdministration s, CancellationToken t) =>
        AdministrationEndpointModule.AsAdmin(c, u, d, t, async _ =>
        {
            if (!P.TryId(jobId, out var id)) return P.Invalid("jobId");
            if (await s.GetExtractionJobAsync(id, t) is not { } job)
                return AdministrationEndpointModule.Problem(404, "NOT_FOUND");
            var candidates = await s.ListJobCandidatesAsync(id, t);
            return Results.Ok(new
            {
                contractVersion = "1",
                job,
                legalStatusVerified = false,
                notice = "Extracted candidate export requires qualified legal verification before publication.",
                summary = new
                {
                    total = candidates.Count,
                    pending = candidates.Count(x => x.ReviewStatus == "PENDING_REVIEW"),
                    needsCorrection = candidates.Count(x => x.ReviewStatus == "NEEDS_CORRECTION"),
                    expertVerified = candidates.Count(x => x.ReviewStatus == "EXPERT_VERIFIED"),
                    rejected = candidates.Count(x => x.ReviewStatus == "REJECTED"),
                    unresolvedJurisdiction = candidates.Count(x => x.JurisdictionStatus != "DOCUMENT_SUPPORTED"),
                    withConflicts = candidates.Count(x => x.ConflictIdsJson != "[]" && !string.IsNullOrWhiteSpace(x.ConflictIdsJson)),
                },
                candidates,
            });
        });

    private static Task<IResult> GetExtractionAsync(string jobId, HttpContext c, ICurrentUser u, IPrincipalDirectory d,
        IRegulationRuleCandidateAdministration s, CancellationToken t) =>
        AdministrationEndpointModule.AsAdmin(c, u, d, t, async _ => !P.TryId(jobId, out var id) ? P.Invalid("jobId")
            : await s.GetExtractionJobAsync(id, t) is { } job ? Results.Ok(job) : AdministrationEndpointModule.Problem(404, "NOT_FOUND"));

    private static Task<IResult> AdminListCandidatesAsync(HttpContext c, ICurrentUser u, IPrincipalDirectory d,
        IRegulationRuleCandidateAdministration s, string? status, string? jurisdiction, string? category, int? page, int? pageSize, CancellationToken t) =>
        AdministrationEndpointModule.AsAdmin(c, u, d, t, async _ =>
            Results.Ok(new { candidates = await s.ListCandidatesAsync(status, jurisdiction, category, page ?? 1, pageSize ?? 50, t) }));

    private static Task<IResult> AdminGetCandidateAsync(string candidateId, HttpContext c, ICurrentUser u, IPrincipalDirectory d,
        IRegulationRuleCandidateAdministration s, CancellationToken t) =>
        AdministrationEndpointModule.AsAdmin(c, u, d, t, async _ => !P.TryId(candidateId, out var id) ? P.Invalid("candidateId")
            : await s.GetCandidateAsync(id, t) is { } row ? Results.Ok(row) : AdministrationEndpointModule.Problem(404, "NOT_FOUND"));

    private static Task<IResult> StaffListCandidatesAsync(HttpContext c, ICurrentUser u, IPrincipalDirectory d,
        IRegulationRuleCandidateAdministration s, string? status, string? jurisdiction, string? category, int? page, int? pageSize, CancellationToken t) =>
        AdministrationEndpointModule.AsStaff(c, u, d, t, async p => p.CanView(AdminModules.RegulatoryConstraints)
            ? Results.Ok(new { candidates = await s.ListCandidatesAsync(status, jurisdiction, category, page ?? 1, pageSize ?? 50, t) })
            : AdministrationEndpointModule.Denied());

    private static Task<IResult> StaffGetCandidateAsync(string candidateId, HttpContext c, ICurrentUser u, IPrincipalDirectory d,
        IRegulationRuleCandidateAdministration s, CancellationToken t) =>
        AdministrationEndpointModule.AsStaff(c, u, d, t, async p => !p.CanView(AdminModules.RegulatoryConstraints)
            ? AdministrationEndpointModule.Denied()
            : !P.TryId(candidateId, out var id) ? P.Invalid("candidateId")
            : await s.GetCandidateAsync(id, t) is { } row ? Results.Ok(row) : AdministrationEndpointModule.Problem(404, "NOT_FOUND"));

    private static Task<IResult> CorrectCandidateAsync(string candidateId, HttpContext c, ICurrentUser u, IPrincipalDirectory d,
        IRegulationRuleCandidateAdministration s, CancellationToken t) =>
        AdministrationEndpointModule.AsAdmin(c, u, d, t, async p =>
        {
            if (!P.TryId(candidateId, out var id)) return P.Invalid("candidateId");
            var body = await P.ReadAsync<CorrectCandidateHttpRequest>(c, t);
            if (body.Failure is not null) return body.Failure;
            var r = body.Value!;
            if (r.ExpectedRowVersion is not { } rv) return P.Invalid("expectedRowVersion");
            return Map(await s.CorrectCandidateAsync(p.UserId, id, new(r.Comparator, r.NormalizedValue, r.NormalizedUnit,
                r.JurisdictionId, r.Zone, r.ConditionsJson, r.ExceptionsJson, r.ReviewNote, rv), t), x => x);
        });

    private static Task<IResult> VerifyCandidateAsync(string candidateId, HttpContext c, ICurrentUser u, IPrincipalDirectory d,
        IRegulationRuleCandidateAdministration s, CancellationToken t) =>
        AdministrationEndpointModule.AsAdmin(c, u, d, t, async p =>
        {
            if (!P.TryId(candidateId, out var id)) return P.Invalid("candidateId");
            var body = await P.ReadAsync<VerifyCandidateHttpRequest>(c, t);
            if (body.Failure is not null) return body.Failure;
            var r = body.Value!;
            if (r.ExpectedRowVersion is not { } rv) return P.Invalid("expectedRowVersion");
            return Map(await s.VerifyCandidateAsync(p.UserId, id, rv, r.ReviewReference ?? "", r.Note, t), x => x);
        });

    private static Task<IResult> RejectCandidateAsync(string candidateId, HttpContext c, ICurrentUser u, IPrincipalDirectory d,
        IRegulationRuleCandidateAdministration s, CancellationToken t) =>
        AdministrationEndpointModule.AsAdmin(c, u, d, t, async p =>
        {
            if (!P.TryId(candidateId, out var id)) return P.Invalid("candidateId");
            var body = await P.ReadAsync<RejectCandidateHttpRequest>(c, t);
            if (body.Failure is not null) return body.Failure;
            var r = body.Value!;
            if (r.ExpectedRowVersion is not { } rv) return P.Invalid("expectedRowVersion");
            return Map(await s.RejectCandidateAsync(p.UserId, id, rv, r.Reason ?? "", t), x => x);
        });

    private static Task<IResult> SubmitPublicationAsync(string candidateId, HttpContext c, ICurrentUser u, IPrincipalDirectory d,
        IRegulationRuleCandidateAdministration s, CancellationToken t) =>
        AdministrationEndpointModule.AsAdmin(c, u, d, t, async p =>
        {
            if (!P.TryId(candidateId, out var id)) return P.Invalid("candidateId");
            var body = await P.ReadAsync<SubmitPublicationHttpRequest>(c, t);
            if (body.Failure is not null) return body.Failure;
            var r = body.Value!;
            if (string.IsNullOrWhiteSpace(r.ConstraintKey)) return P.Invalid("constraintKey");
            if (string.IsNullOrWhiteSpace(r.RuleSetVersion)) return P.Invalid("ruleSetVersion");
            return Map(await s.SubmitPublicationProposalAsync(p.UserId, id, r.ConstraintKey.Trim(), r.RuleSetVersion.Trim(), r.Note, t),
                proposalId => new { proposalId }, created: true);
        });

    private static IResult Map<T>(RegulationReviewResult<T> result, Func<T, object> body, bool created = false) => result.Status switch
    {
        RegulationReviewStatus.Success => created ? Results.Json(body(result.Value!), statusCode: 201) : Results.Ok(body(result.Value!)),
        RegulationReviewStatus.NotFound => AdministrationEndpointModule.Problem(404, result.Code ?? "NOT_FOUND"),
        RegulationReviewStatus.Conflict => AdministrationEndpointModule.Problem(409, result.Code ?? "CONFLICT"),
        RegulationReviewStatus.Unavailable => AdministrationEndpointModule.Problem(503, result.Code ?? "REGULATION_PROVIDER_UNAVAILABLE"),
        _ => AdministrationEndpointModule.Problem(422, result.Code ?? "VALIDATION_FAILED"),
    };

    public sealed record StartExtractionHttpRequest(string? DocumentId, int? MaxCandidates = null);
    public sealed record CorrectCandidateHttpRequest(string? Comparator, double? NormalizedValue, string? NormalizedUnit,
        string? JurisdictionId, string? Zone, string? ConditionsJson, string? ExceptionsJson, string? ReviewNote, long? ExpectedRowVersion);
    public sealed record VerifyCandidateHttpRequest(long? ExpectedRowVersion, string? ReviewReference, string? Note = null);
    public sealed record RejectCandidateHttpRequest(long? ExpectedRowVersion, string? Reason);
    public sealed record SubmitPublicationHttpRequest(string? ConstraintKey, string? RuleSetVersion, string? Note = null);
}
