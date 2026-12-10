using BuildMind.API.Errors;
using BuildMind.API.Routing;
using BuildMind.Application.Abstractions.Errors;
using BuildMind.Application.Features.PlanEditor.Diagnostics;
using BuildMind.Application.Features.PlanEditor.Editing;
using BuildMind.Application.Features.PlanEditor.Integration;
using BuildMind.Application.Features.PlanEditor.Mutations;

namespace BuildMind.API.Endpoints.PlanEditor;

/// <summary>
/// Development-only composition of the two approved revision reads and the
/// atomic Candidate Reject endpoint. Other mutation routes stay unregistered.
/// </summary>
public sealed class CandidateRejectEndpointModule : IApiEndpointModule
{
    public void MapEndpoints(RouteGroupBuilder apiV1)
    {
        ArgumentNullException.ThrowIfNull(apiV1);
        PlanEditorEndpointModule.MapRevisionHistoryEndpoints(apiV1);
        var plans = apiV1.MapGroup("/projects/{projectId}/plans/{planId}")
            .WithTags("Plan Editor")
            .RequireAuthorization();
        plans.MapPost("/candidates/{candidateId}/reject", RejectAsync)
            .WithName("RejectPlanEditCandidate");
    }

    private static async Task<IResult> RejectAsync(
        string projectId,
        string planId,
        string candidateId,
        HttpContext context,
        IAtomicCandidateRejectService service,
        CancellationToken cancellationToken)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (!TryIdentity(projectId, out var project) ||
            !TryIdentity(planId, out var plan) ||
            !TryIdentity(candidateId, out var candidate))
        {
            return ApiProblems.ValidationFailed(
                new Dictionary<string, string[]>
                {
                    ["route"] = ["Nonempty projectId, planId and candidateId values are required."],
                });
        }

        var response = await service.RejectAsync(
            project, plan, candidate, cancellationToken).ConfigureAwait(false);
        if (response is null || response.Result is null ||
            !Enum.IsDefined(response.Result.Status))
        {
            return Problem(
                StatusCodes.Status500InternalServerError,
                PlanEditorErrorCodes.InvalidDependencyResponse);
        }

        var status = response.Result.Status;
        if (status is AtomicMutationStatus.Succeeded or AtomicMutationStatus.MatchingDuplicate)
        {
            var payload = response.Candidate;
            if (payload is null ||
                payload.ProjectId != project ||
                payload.PlanId != plan ||
                payload.CandidateId != candidate ||
                payload.State != CandidatePreviewStatus.Rejected ||
                string.IsNullOrWhiteSpace(payload.GeometryHash) ||
                payload.ValidationEvidenceId == Guid.Empty)
            {
                return Problem(
                    StatusCodes.Status500InternalServerError,
                    PlanEditorErrorCodes.InvalidDependencyResponse);
            }

            return Results.Ok(new CandidateActionHttpResponse(
                candidate, project, plan, CandidatePreviewStatus.Rejected.ToString(), null));
        }

        if (response.Candidate is not null)
        {
            return Problem(
                StatusCodes.Status500InternalServerError,
                PlanEditorErrorCodes.InvalidDependencyResponse);
        }

        return status switch
        {
            AtomicMutationStatus.AuthorizationDenied =>
                Problem(StatusCodes.Status404NotFound, SharedErrorCodes.NotFound),
            AtomicMutationStatus.AuthorizationVersionMismatch =>
                Problem(StatusCodes.Status409Conflict, PlanEditorErrorCodes.RevisionConflict),
            AtomicMutationStatus.CandidateStateConflict =>
                Problem(StatusCodes.Status409Conflict, PlanEditorErrorCodes.CandidateBindingMismatch),
            AtomicMutationStatus.FingerprintConflict =>
                Problem(StatusCodes.Status409Conflict, PlanEditorErrorCodes.DuplicateCommand),
            AtomicMutationStatus.DependencyUnavailable =>
                Problem(StatusCodes.Status503ServiceUnavailable, PlanEditorErrorCodes.DependencyUnavailable),
            AtomicMutationStatus.TransactionOutcomeUnknown =>
                Problem(StatusCodes.Status500InternalServerError, PlanEditorErrorCodes.TransactionOutcomeUnknown),
            AtomicMutationStatus.PersistenceFailure =>
                Problem(StatusCodes.Status500InternalServerError, PlanEditorErrorCodes.PersistenceFailure),
            _ => Problem(
                StatusCodes.Status500InternalServerError,
                PlanEditorErrorCodes.InvalidDependencyResponse),
        };
    }

    private static bool TryIdentity(string value, out Guid identity) =>
        Guid.TryParse(value, out identity) && identity != Guid.Empty;

    private static IResult Problem(int status, string code) =>
        Results.Problem(
            statusCode: status,
            type: ProblemDetailsDefaults.GetTypeForCode(code),
            detail: status == StatusCodes.Status500InternalServerError
                ? ProblemDetailsDefaults.InternalErrorDetail
                : null,
            extensions: new Dictionary<string, object?>
            {
                [ProblemDetailsDefaults.CodeExtension] = code,
            });
}
