using System.Text.Json;
using System.Text.Json.Serialization;
using BuildMind.Application.Features.PlanEditor.Editing;
using BuildMind.Application.Features.PlanEditor.Integration;
using BuildMind.Infrastructure.Persistence.Records.PlanEditor;

namespace BuildMind.Infrastructure.Persistence.Repositories.PlanEditor;

internal static class M3CandidateRejectReceiptCodec
{
    internal const int PayloadVersion = 1;

    private static readonly JsonSerializerOptions Json = new()
    {
        AllowDuplicateProperties = false,
        PropertyNameCaseInsensitive = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        WriteIndented = false,
    };

    internal static AtomicMutationReceiptRecord Create(
        CandidateRejectMutationRequest request,
        AtomicCandidatePayload candidate,
        DateTimeOffset recordedAtUtc)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(candidate);

        var scope = request.Scope;
        ValidateCandidate(candidate, scope.ProjectId, scope.PlanId, request.CandidateId);

        var payload = new CandidateRejectReceiptPayload(
            PayloadVersion,
            "CandidateReject",
            scope.ProjectId,
            scope.PlanId,
            request.CandidateId,
            "Rejected",
            candidate.GeometryHash,
            candidate.ValidationEvidenceId);

        return new AtomicMutationReceiptRecord
        {
            ProjectId = scope.ProjectId,
            PlanId = scope.PlanId,
            OperationId = scope.OperationId,
            Operation = AtomicReceiptOperation.CandidateReject,
            FingerprintProfileVersion = request.Mutation.FingerprintProfileVersion,
            Fingerprint = request.Mutation.Fingerprint.Value!,
            AuthenticatedActorId = scope.TrustedActorId,
            AuthorizationVersion = scope.AuthorizationVersion.Value,
            DurableOutcomeId = request.CandidateId,
            OutcomePayloadVersion = PayloadVersion,
            OutcomePayloadJson = JsonSerializer.Serialize(payload, Json),
            RecordedAtUtc = recordedAtUtc,
        };
    }

    internal static AtomicCandidatePayload Read(
        AtomicMutationReceiptRecord receipt,
        Guid expectedProjectId,
        Guid expectedPlanId,
        Guid expectedCandidateId)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        if (receipt.Operation != AtomicReceiptOperation.CandidateReject ||
            receipt.OutcomePayloadVersion != PayloadVersion ||
            receipt.DurableOutcomeId != expectedCandidateId)
        {
            throw new InvalidDataException("Candidate Reject receipt metadata is unsupported or inconsistent.");
        }

        CandidateRejectReceiptPayload payload;
        try
        {
            payload = JsonSerializer.Deserialize<CandidateRejectReceiptPayload>(
                receipt.OutcomePayloadJson, Json)
                ?? throw new InvalidDataException("Candidate Reject receipt payload is missing.");
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException("Candidate Reject receipt payload is invalid.", exception);
        }

        if (payload.Version != PayloadVersion ||
            !string.Equals(payload.Operation, "CandidateReject", StringComparison.Ordinal) ||
            payload.ProjectId != expectedProjectId ||
            payload.PlanId != expectedPlanId ||
            payload.CandidateId != expectedCandidateId ||
            !string.Equals(payload.State, "Rejected", StringComparison.Ordinal) ||
            payload.CandidateId != receipt.DurableOutcomeId)
        {
            throw new InvalidDataException("Candidate Reject receipt payload bindings are inconsistent.");
        }

        try
        {
            return AtomicCandidatePayload.Create(
                payload.CandidateId,
                payload.ProjectId,
                payload.PlanId,
                CandidatePreviewStatus.Rejected,
                payload.GeometryHash,
                payload.ValidationEvidenceId);
        }
        catch (ArgumentException exception)
        {
            throw new InvalidDataException("Candidate Reject receipt outcome is invalid.", exception);
        }
    }

    internal static AtomicCandidatePayload Read(
        AtomicMutationReceiptRecord receipt,
        CandidateRejectMutationRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var scope = request.Scope;
        var expected = new M3ReceiptExpectation(
            scope.ProjectId,
            scope.PlanId,
            scope.OperationId,
            AtomicReceiptOperation.CandidateReject,
            scope.TrustedActorId,
            scope.AuthorizationVersion.Value,
            request.Mutation.FingerprintProfileVersion,
            request.Mutation.Fingerprint);
        if (M3ReceiptIdentityGuard.Compare(
                expected,
                request.Mutation.OperationId,
                AtomicReceiptOperation.CandidateReject,
                receipt) != M3ReceiptIdentityMatch.MetadataMatches)
        {
            throw new InvalidDataException(
                "Candidate Reject receipt identity does not match the request.");
        }

        return Read(receipt, scope.ProjectId, scope.PlanId, request.CandidateId);
    }

    private static void ValidateCandidate(
        AtomicCandidatePayload candidate,
        Guid projectId,
        Guid planId,
        Guid candidateId)
    {
        if (candidate.ProjectId != projectId ||
            candidate.PlanId != planId ||
            candidate.CandidateId != candidateId ||
            candidate.State != CandidatePreviewStatus.Rejected)
        {
            throw new ArgumentException(
                "Candidate Reject receipt outcome does not match its mutation scope.",
                nameof(candidate));
        }
    }

    private sealed record CandidateRejectReceiptPayload(
        [property: JsonPropertyName("version")] int Version,
        [property: JsonPropertyName("operation")] string Operation,
        [property: JsonPropertyName("projectId")] Guid ProjectId,
        [property: JsonPropertyName("planId")] Guid PlanId,
        [property: JsonPropertyName("candidateId")] Guid CandidateId,
        [property: JsonPropertyName("state")] string State,
        [property: JsonPropertyName("geometryHash")] string GeometryHash,
        [property: JsonPropertyName("validationEvidenceId")] Guid ValidationEvidenceId);
}
