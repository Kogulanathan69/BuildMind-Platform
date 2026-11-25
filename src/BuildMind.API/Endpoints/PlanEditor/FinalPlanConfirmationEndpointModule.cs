using System.Text.Json;
using System.Text.Json.Serialization;
using BuildMind.API.Errors;
using BuildMind.API.Routing;
using BuildMind.Application.Abstractions;
using BuildMind.Application.Abstractions.Errors;
using BuildMind.Application.Features.PlanEditor.Confirmation;
using BuildMind.Application.Features.PlanEditor.Contracts;
using BuildMind.Application.Features.PlanEditor.Diagnostics;

namespace BuildMind.API.Endpoints.PlanEditor;

/// <summary>
/// Unregistered M3 HTTP contract for final confirmation. Production composition stays disabled until
/// M1 lifecycle, M4 atomic persistence and M5 confirmed-snapshot publication contracts are approved.
/// </summary>
public sealed class FinalPlanConfirmationEndpointModule : IApiEndpointModule
{
    private static readonly JsonSerializerOptions StrictJson = new(PlanEditorJson.StrictOptions)
    {
        AllowDuplicateProperties = false,
    };

    public void MapEndpoints(RouteGroupBuilder apiV1)
    {
        ArgumentNullException.ThrowIfNull(apiV1);

        apiV1.MapPost(
                "/projects/{projectId}/plans/{planId}/confirm",
                ConfirmAsync)
            .WithTags("Plan Editor")
            .WithName("ConfirmFinalPlan")
            .RequireAuthorization();
    }

    private static async Task<IResult> ConfirmAsync(
        string projectId,
        string planId,
        HttpContext context,
        ICurrentUser currentUser,
        IFinalPlanConfirmationApplicationFacade confirmations,
        CancellationToken cancellationToken)
    {
        NoStore(context);

        if (!TryReadActor(currentUser, out var actorId))
            return Problem(StatusCodes.Status401Unauthorized, SharedErrorCodes.Unauthenticated);
        if (!context.Request.HasJsonContentType())
            return Problem(StatusCodes.Status415UnsupportedMediaType, SharedErrorCodes.UnsupportedMediaType);

        FinalPlanConfirmationHttpRequest? request;
        try
        {
            request = await context.Request
                .ReadFromJsonAsync<FinalPlanConfirmationHttpRequest>(StrictJson, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is JsonException or NotSupportedException)
        {
            return InvalidRequest();
        }

        if (!FinalPlanConfirmationHttpRequestValidator.TryCreateCommand(
                projectId,
                planId,
                request,
                out var command))
        {
            return InvalidRequest();
        }

        var result = await confirmations
            .ConfirmAsync(command!, cancellationToken)
            .ConfigureAwait(false);

        return MapResult(result, command!, actorId);
    }

    internal static IResult MapResult(
        ConfirmationResult? result,
        ConfirmPlanCommand expected,
        Guid expectedActorId)
    {
        ArgumentNullException.ThrowIfNull(expected);

        if (expectedActorId == Guid.Empty || result is null || !Enum.IsDefined(result.Status))
            return InvalidDependency();

        if (result.Status == ConfirmationStatus.Confirmed)
            return MapConfirmed(result, expected, expectedActorId);

        if (result.Confirmation is not null)
            return InvalidDependency();

        if (result.Status == ConfirmationStatus.TransactionOutcomeUnknown)
        {
            if (result.ExpectedConfirmationId is not { } expectedConfirmationId ||
                expectedConfirmationId == Guid.Empty ||
                result.ExpectedRevisionId != expected.RevisionId ||
                result.PublicationStatus != ConfirmationPublicationStatus.NotAttempted)
            {
                return InvalidDependency();
            }

            return Problem(
                StatusCodes.Status500InternalServerError,
                PlanEditorErrorCodes.TransactionOutcomeUnknown);
        }

        if (result.ExpectedConfirmationId is not null ||
            result.ExpectedRevisionId is not null ||
            result.PublicationStatus != ConfirmationPublicationStatus.NotAttempted)
        {
            return InvalidDependency();
        }

        return result.Status switch
        {
            ConfirmationStatus.Unauthorized or ConfirmationStatus.RevisionNotFound =>
                Problem(StatusCodes.Status404NotFound, SharedErrorCodes.NotFound),
            ConfirmationStatus.GeometryHashMismatch =>
                Problem(StatusCodes.Status409Conflict, PlanEditorErrorCodes.GeometryHashMismatch),
            ConfirmationStatus.StaleInputs =>
                Problem(StatusCodes.Status409Conflict, PlanEditorErrorCodes.CandidateBindingMismatch),
            ConfirmationStatus.NotCurrentRevision =>
                Problem(StatusCodes.Status409Conflict, PlanEditorErrorCodes.RevisionConflict),
            ConfirmationStatus.ValidationStale =>
                Problem(StatusCodes.Status422UnprocessableEntity, PlanEditorErrorCodes.ValidationEvidenceExpired),
            ConfirmationStatus.BlockingIssues =>
                Problem(StatusCodes.Status422UnprocessableEntity, PlanEditorErrorCodes.ConfirmationBlocked),
            ConfirmationStatus.WarningAcknowledgementRequired =>
                Problem(StatusCodes.Status422UnprocessableEntity, PlanEditorErrorCodes.WarningAcknowledgementRequired),
            ConfirmationStatus.DependencyUnavailable =>
                Problem(StatusCodes.Status503ServiceUnavailable, PlanEditorErrorCodes.DependencyUnavailable),
            ConfirmationStatus.DependencyTimeout =>
                Problem(StatusCodes.Status504GatewayTimeout, PlanEditorErrorCodes.DependencyTimeout),
            ConfirmationStatus.InvalidDependencyResponse =>
                Problem(StatusCodes.Status500InternalServerError, PlanEditorErrorCodes.InvalidDependencyResponse),
            ConfirmationStatus.UnexpectedInternalFailure =>
                Problem(StatusCodes.Status500InternalServerError, PlanEditorErrorCodes.UnexpectedInternalFailure),

            // Exact-duplicate semantics remain an M4 contract decision. Do not advertise conflict or success yet.
            ConfirmationStatus.AlreadyConfirmed => UnsettledContract(),
            _ => InvalidDependency(),
        };
    }

    private static IResult MapConfirmed(
        ConfirmationResult result,
        ConfirmPlanCommand expected,
        Guid expectedActorId)
    {
        var confirmation = result.Confirmation;
        if (confirmation is null ||
            result.ExpectedConfirmationId is not null ||
            result.ExpectedRevisionId is not null ||
            confirmation.ConfirmationId == Guid.Empty ||
            confirmation.ProjectId != expected.ProjectId ||
            confirmation.PlanId != expected.PlanId ||
            confirmation.ConfirmedRevisionId != expected.RevisionId ||
            !string.Equals(confirmation.GeometryHash, expected.ExpectedGeometryHash, StringComparison.Ordinal) ||
            confirmation.ValidationId == Guid.Empty ||
            confirmation.ConfirmedBy != expectedActorId ||
            confirmation.ConfirmedAtUtc == default ||
            confirmation.WarningAcknowledgement != expected.AcknowledgedWarnings)
        {
            return InvalidDependency();
        }

        if (result.PublicationStatus == ConfirmationPublicationStatus.Acknowledged)
        {
            return Results.Ok(new FinalPlanConfirmationHttpResponse(
                confirmation.ConfirmationId,
                confirmation.ConfirmedRevisionId,
                confirmation.ConfirmedAtUtc,
                result.PublicationStatus.ToString()));
        }

        // A committed confirmation with an unknown M5 publication outcome must not be called success or failure
        // until the delivery/reconciliation contract is approved.
        return result.PublicationStatus == ConfirmationPublicationStatus.OutcomeUnknown
            ? UnsettledContract()
            : InvalidDependency();
    }

    private static IResult InvalidRequest() =>
        Problem(StatusCodes.Status400BadRequest, SharedErrorCodes.ValidationFailed);

    private static IResult InvalidDependency() =>
        Problem(StatusCodes.Status500InternalServerError, PlanEditorErrorCodes.InvalidDependencyResponse);

    private static IResult UnsettledContract() =>
        Problem(StatusCodes.Status500InternalServerError, SharedErrorCodes.InternalError);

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

public sealed record FinalPlanConfirmationHttpRequest(
    [property: JsonPropertyName("revisionId")] Guid? RevisionId,
    [property: JsonPropertyName("expectedGeometryHash")] string? ExpectedGeometryHash,
    [property: JsonPropertyName("acknowledgedWarnings")] bool? AcknowledgedWarnings);

public sealed record FinalPlanConfirmationHttpResponse(
    Guid ConfirmationId,
    Guid RevisionId,
    DateTimeOffset ConfirmedAtUtc,
    string PublicationStatus);

internal static class FinalPlanConfirmationHttpRequestValidator
{
    private const string HashPrefix = "sha256:";
    private const int Sha256HexLength = 64;

    public static bool TryCreateCommand(
        string projectId,
        string planId,
        FinalPlanConfirmationHttpRequest? request,
        out ConfirmPlanCommand? command)
    {
        command = null;
        if (!TryReadIdentity(projectId, out var project) ||
            !TryReadIdentity(planId, out var plan) ||
            request?.RevisionId is not { } revision ||
            revision == Guid.Empty ||
            request.AcknowledgedWarnings is not { } acknowledgedWarnings ||
            !IsCanonicalSha256(request.ExpectedGeometryHash))
        {
            return false;
        }

        command = new ConfirmPlanCommand(
            project,
            plan,
            revision,
            request.ExpectedGeometryHash!,
            acknowledgedWarnings);
        return true;
    }

    private static bool TryReadIdentity(string value, out Guid identity) =>
        Guid.TryParse(value, out identity) && identity != Guid.Empty;

    private static bool IsCanonicalSha256(string? value)
    {
        if (value is null ||
            value.Length != HashPrefix.Length + Sha256HexLength ||
            !value.StartsWith(HashPrefix, StringComparison.Ordinal))
        {
            return false;
        }

        foreach (var character in value.AsSpan(HashPrefix.Length))
        {
            if (character is not (>= '0' and <= '9') and not (>= 'a' and <= 'f'))
                return false;
        }

        return true;
    }
}
