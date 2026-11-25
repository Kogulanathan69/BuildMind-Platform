using System.Text.Json;
using System.Text.Json.Serialization;
using BuildMind.API.Errors;
using BuildMind.API.Routing;
using BuildMind.Application.Abstractions;
using BuildMind.Application.Abstractions.Errors;
using BuildMind.Application.Features.PlanEditor.Contracts;
using BuildMind.Application.Features.PlanEditor.Diagnostics;
using BuildMind.Application.Features.PlanEditor.Editing;

namespace BuildMind.API.Endpoints.PlanEditor;

/// <summary>
/// Isolated M3 HTTP contract for AI edit proposals. Production composition stays disabled until the
/// real M7 proposal adapter, M6 validation and M4 atomic candidate persistence are approved and available.
/// </summary>
public sealed class AiEditProposalEndpointModule : IApiEndpointModule
{
    private static readonly JsonSerializerOptions StrictJson = new(PlanEditorJson.StrictOptions)
    {
        AllowDuplicateProperties = false,
    };

    public void MapEndpoints(RouteGroupBuilder apiV1)
    {
        ArgumentNullException.ThrowIfNull(apiV1);

        apiV1.MapPost(
                "/projects/{projectId}/plans/{planId}/ai-edit/proposals",
                ProposeAsync)
            .WithTags("Plan Editor")
            .WithName("CreateAiEditProposal")
            .RequireAuthorization();
    }

    private static async Task<IResult> ProposeAsync(
        string projectId,
        string planId,
        HttpContext context,
        ICurrentUser currentUser,
        IAiEditApplicationFacade facade,
        CancellationToken cancellationToken)
    {
        NoStore(context);

        if (!TryReadActor(currentUser, out var actorId))
            return Problem(StatusCodes.Status401Unauthorized, SharedErrorCodes.Unauthenticated);
        if (!context.Request.HasJsonContentType())
            return Problem(StatusCodes.Status415UnsupportedMediaType, SharedErrorCodes.UnsupportedMediaType);

        AiEditProposalHttpRequest? request;
        try
        {
            request = await context.Request
                .ReadFromJsonAsync<AiEditProposalHttpRequest>(StrictJson, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is JsonException or NotSupportedException)
        {
            return InvalidRequest();
        }

        if (!AiEditProposalHttpRequestValidator.TryCreateCommand(
                projectId,
                planId,
                request,
                context.TraceIdentifier,
                out var command))
        {
            return InvalidRequest();
        }

        var result = await facade
            .PreviewAsync(command!, cancellationToken)
            .ConfigureAwait(false);

        return MapResult(result, command!, actorId);
    }

    internal static IResult MapResult(
        AiEditOrchestrationResult? result,
        AiEditPreviewCommand expected,
        Guid expectedActorId)
    {
        ArgumentNullException.ThrowIfNull(expected);

        if (result is null || !Enum.IsDefined(result.Status))
            return InvalidDependency();

        if (result.Status == AiEditOrchestrationStatus.CandidateCreated)
        {
            if (result.Diagnostic is not null ||
                !PlanEditorEndpointModule.TryValidateCandidate(
                    result.Candidate,
                    expectedActorId,
                    expected.ProjectId,
                    expected.PlanId,
                    expectedCandidateId: null,
                    expected.ExpectedBaseRevisionId,
                    expectedCommandId: null,
                    CandidatePreviewStatus.Pending,
                    out var geometry))
            {
                return InvalidDependency();
            }

            var candidate = result.Candidate!;
            return Results.Json(
                new AiEditProposalHttpResponse(
                    candidate.CandidateId,
                    candidate.ProjectId,
                    candidate.PlanId,
                    candidate.BaseRevisionId,
                    candidate.GeometryHash,
                    geometry!,
                    candidate.Validation,
                    candidate.CreatedAtUtc,
                    candidate.ExpiresAtUtc),
                statusCode: StatusCodes.Status201Created);
        }

        if (result.Candidate is not null)
        {
            if (result.Status != AiEditOrchestrationStatus.CandidatePersistenceOutcomeUnknown ||
                !PlanEditorEndpointModule.TryValidateCandidate(
                    result.Candidate,
                    expectedActorId,
                    expected.ProjectId,
                    expected.PlanId,
                    expectedCandidateId: null,
                    expected.ExpectedBaseRevisionId,
                    expectedCommandId: null,
                    CandidatePreviewStatus.Pending,
                    out _))
            {
                return InvalidDependency();
            }
        }

        return result.Status switch
        {
            AiEditOrchestrationStatus.InvalidRequest =>
                Problem(StatusCodes.Status400BadRequest, PlanEditorErrorCodes.InvalidEditCommand),
            AiEditOrchestrationStatus.Unauthorized or AiEditOrchestrationStatus.RevisionNotFound =>
                Problem(StatusCodes.Status404NotFound, SharedErrorCodes.NotFound),
            AiEditOrchestrationStatus.StaleBaseRevision =>
                Problem(StatusCodes.Status409Conflict, PlanEditorErrorCodes.RevisionConflict),
            AiEditOrchestrationStatus.StaleInputs =>
                Problem(StatusCodes.Status409Conflict, PlanEditorErrorCodes.CandidateBindingMismatch),
            AiEditOrchestrationStatus.ProposalUnavailable or AiEditOrchestrationStatus.DependencyUnavailable =>
                Problem(StatusCodes.Status503ServiceUnavailable, PlanEditorErrorCodes.DependencyUnavailable),
            AiEditOrchestrationStatus.ProposalRejected or AiEditOrchestrationStatus.ProposalInvalid =>
                Problem(StatusCodes.Status422UnprocessableEntity, PlanEditorErrorCodes.AiProposalInvalid),
            AiEditOrchestrationStatus.DependencyTimeout =>
                Problem(StatusCodes.Status504GatewayTimeout, PlanEditorErrorCodes.DependencyTimeout),
            AiEditOrchestrationStatus.CandidateRejected =>
                Problem(StatusCodes.Status422UnprocessableEntity, PlanEditorErrorCodes.InvalidDependencyResponse),
            AiEditOrchestrationStatus.CandidatePersistenceOutcomeUnknown =>
                Problem(StatusCodes.Status500InternalServerError, PlanEditorErrorCodes.PersistenceOutcomeUnknown),
            AiEditOrchestrationStatus.ValidationUnavailable =>
                Problem(StatusCodes.Status503ServiceUnavailable, PlanEditorErrorCodes.ValidationUnavailable),
            AiEditOrchestrationStatus.ValidationRejected =>
                Problem(StatusCodes.Status422UnprocessableEntity, PlanEditorErrorCodes.ValidationEvidenceInvalid),
            AiEditOrchestrationStatus.InvalidDependencyResponse => InvalidDependency(),
            AiEditOrchestrationStatus.UnexpectedInternalFailure =>
                Problem(StatusCodes.Status500InternalServerError, PlanEditorErrorCodes.UnexpectedInternalFailure),
            _ => InvalidDependency(),
        };
    }

    private static bool TryReadActor(ICurrentUser currentUser, out Guid actorId)
    {
        ArgumentNullException.ThrowIfNull(currentUser);
        if (currentUser.UserId is { } resolved && resolved != Guid.Empty)
        {
            actorId = resolved;
            return true;
        }

        actorId = Guid.Empty;
        return false;
    }

    private static IResult InvalidRequest() =>
        Problem(StatusCodes.Status400BadRequest, SharedErrorCodes.ValidationFailed);

    private static IResult InvalidDependency() =>
        Problem(StatusCodes.Status500InternalServerError, PlanEditorErrorCodes.InvalidDependencyResponse);

    private static IResult Problem(int status, string code) =>
        Results.Problem(
            statusCode: status,
            type: ProblemDetailsDefaults.GetTypeForCode(code),
            extensions: new Dictionary<string, object?>
            {
                [ProblemDetailsDefaults.CodeExtension] = code,
            });

    private static void NoStore(HttpContext context) =>
        context.Response.Headers.CacheControl = "no-store";
}

public sealed record AiEditProposalHttpRequest(
    [property: JsonPropertyName("expectedBaseRevisionId")] Guid? ExpectedBaseRevisionId,
    [property: JsonPropertyName("customerInstruction")] string? CustomerInstruction);

public sealed record AiEditProposalHttpResponse(
    Guid CandidateId,
    Guid ProjectId,
    Guid PlanId,
    Guid BaseRevisionId,
    string GeometryHash,
    PlanGeometryDto CandidateGeometry,
    PlanValidationReferenceDto Validation,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset ExpiresAtUtc);

internal static class AiEditProposalHttpRequestValidator
{
    public const int MaximumInstructionLength = 2000;

    public static bool TryCreateCommand(
        string projectId,
        string planId,
        AiEditProposalHttpRequest? request,
        string correlationId,
        out AiEditPreviewCommand? command)
    {
        command = null;
        if (!TryReadIdentity(projectId, out var project) ||
            !TryReadIdentity(planId, out var plan) ||
            request?.ExpectedBaseRevisionId is not { } baseRevision ||
            baseRevision == Guid.Empty ||
            string.IsNullOrWhiteSpace(request.CustomerInstruction) ||
            request.CustomerInstruction.Length > MaximumInstructionLength ||
            string.IsNullOrWhiteSpace(correlationId))
        {
            return false;
        }

        command = new AiEditPreviewCommand(
            project,
            plan,
            baseRevision,
            request.CustomerInstruction,
            correlationId);
        return true;
    }

    private static bool TryReadIdentity(string value, out Guid identity) =>
        Guid.TryParse(value, out identity) && identity != Guid.Empty;
}
