using System.Text.Json;
using System.Text.Json.Serialization;
using BuildMind.Application.Features.PlanEditor.Editing;
using BuildMind.Application.Features.PlanEditor.Integration;
using BuildMind.Infrastructure.Persistence.Records.PlanEditor;

namespace BuildMind.Infrastructure.Persistence.Repositories.PlanEditor;

internal static class M3CandidateExpireReceiptCodec
{
    internal const int PayloadVersion = 1;
    private static readonly JsonSerializerOptions Json = new()
    {
        AllowDuplicateProperties = false,
        PropertyNameCaseInsensitive = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        WriteIndented = false,
    };

    internal static AtomicMutationReceiptRecord Create(CandidateExpireMutationRequest request,
        AtomicCandidatePayload candidate, DateTimeOffset recordedAtUtc)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(candidate);
        var scope = request.Scope;
        if (candidate.ProjectId != scope.ProjectId || candidate.PlanId != scope.PlanId ||
            candidate.CandidateId != request.CandidateId || candidate.State != CandidatePreviewStatus.Expired)
            throw new ArgumentException("Candidate Expire outcome does not match its mutation scope.", nameof(candidate));

        var payload = new Payload(PayloadVersion, "CandidateExpire", scope.ProjectId,
            scope.PlanId, request.CandidateId, "Expired",
            candidate.GeometryHash, candidate.ValidationEvidenceId);
        return new AtomicMutationReceiptRecord
        {
            ProjectId = scope.ProjectId, PlanId = scope.PlanId, OperationId = scope.OperationId,
            Operation = AtomicReceiptOperation.CandidateExpire,
            FingerprintProfileVersion = request.Mutation.FingerprintProfileVersion,
            Fingerprint = request.Mutation.Fingerprint.Value!,
            AuthenticatedActorId = scope.TrustedActorId,
            AuthorizationVersion = scope.AuthorizationVersion.Value,
            DurableOutcomeId = request.CandidateId, OutcomePayloadVersion = PayloadVersion,
            OutcomePayloadJson = JsonSerializer.Serialize(payload, Json), RecordedAtUtc = recordedAtUtc,
        };
    }

    internal static AtomicCandidatePayload Read(AtomicMutationReceiptRecord receipt,
        Guid projectId, Guid planId, Guid candidateId)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        if (receipt.Operation != AtomicReceiptOperation.CandidateExpire ||
            receipt.OutcomePayloadVersion != PayloadVersion || receipt.DurableOutcomeId != candidateId)
            throw new InvalidDataException("Candidate Expire receipt metadata is inconsistent.");
        Payload payload;
        try { payload = JsonSerializer.Deserialize<Payload>(receipt.OutcomePayloadJson, Json)
            ?? throw new InvalidDataException("Candidate Expire receipt payload is missing."); }
        catch (JsonException exception) { throw new InvalidDataException("Candidate Expire receipt payload is invalid.", exception); }
        if (payload.Version != PayloadVersion || payload.Operation != "CandidateExpire" ||
            payload.ProjectId != projectId || payload.PlanId != planId ||
            payload.CandidateId != candidateId || payload.State != "Expired" ||
            payload.CandidateId != receipt.DurableOutcomeId)
            throw new InvalidDataException("Candidate Expire receipt payload bindings are inconsistent.");
        try { return AtomicCandidatePayload.Create(candidateId, projectId, planId,
            CandidatePreviewStatus.Expired, payload.GeometryHash, payload.ValidationEvidenceId); }
        catch (ArgumentException exception) { throw new InvalidDataException("Candidate Expire receipt outcome is invalid.", exception); }
    }

    internal static AtomicCandidatePayload Read(AtomicMutationReceiptRecord receipt,
        CandidateExpireMutationRequest request)
    {
        var scope = request.Scope;
        var expected = new M3ReceiptExpectation(scope.ProjectId, scope.PlanId, scope.OperationId,
            AtomicReceiptOperation.CandidateExpire, scope.TrustedActorId,
            scope.AuthorizationVersion.Value, request.Mutation.FingerprintProfileVersion,
            request.Mutation.Fingerprint);
        if (M3ReceiptIdentityGuard.Compare(expected, request.Mutation.OperationId,
                AtomicReceiptOperation.CandidateExpire, receipt) != M3ReceiptIdentityMatch.MetadataMatches)
            throw new InvalidDataException("Candidate Expire receipt identity does not match the request.");
        return Read(receipt, scope.ProjectId, scope.PlanId, request.CandidateId);
    }

    private sealed record Payload(
        [property: JsonPropertyName("version")] int Version,
        [property: JsonPropertyName("operation")] string Operation,
        [property: JsonPropertyName("projectId")] Guid ProjectId,
        [property: JsonPropertyName("planId")] Guid PlanId,
        [property: JsonPropertyName("candidateId")] Guid CandidateId,
        [property: JsonPropertyName("state")] string State,
        [property: JsonPropertyName("geometryHash")] string GeometryHash,
        [property: JsonPropertyName("validationEvidenceId")] Guid ValidationEvidenceId);
}
