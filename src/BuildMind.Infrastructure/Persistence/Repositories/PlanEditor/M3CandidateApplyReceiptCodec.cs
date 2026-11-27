using System.Text.Json;
using System.Text.Json.Serialization;
using BuildMind.Application.Features.PlanEditor.Editing;
using BuildMind.Application.Features.PlanEditor.Integration;
using BuildMind.Infrastructure.Persistence.Records.PlanEditor;

namespace BuildMind.Infrastructure.Persistence.Repositories.PlanEditor;

internal sealed record M3CandidateApplyReceiptOutcome(
    AtomicCandidatePayload Candidate,
    AtomicPlanRevisionPayload Revision);

/// <summary>
/// Versioned durable Apply outcome compatible with the existing F02 receipt
/// envelope. This codec does not authorize, transact or reconcile a mutation.
/// </summary>
internal static class M3CandidateApplyReceiptCodec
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
        CandidateApplyMutationRequest request,
        AtomicCandidatePayload candidate,
        AtomicPlanRevisionPayload revision,
        DateTimeOffset recordedAtUtc)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(candidate);
        ArgumentNullException.ThrowIfNull(revision);

        ValidateOutcome(request, candidate, revision);
        M3PlanRevisionRecordMapper.RequireUtcMicroseconds(
            recordedAtUtc, nameof(recordedAtUtc));

        var scope = request.Scope;
        var payload = new CandidateApplyReceiptPayload(
            PayloadVersion,
            "CandidateApply",
            scope.ProjectId,
            scope.PlanId,
            request.CandidateId,
            "Applied",
            candidate.GeometryHash,
            candidate.ValidationEvidenceId,
            revision.RevisionId,
            revision.Geometry.SchemaVersion,
            revision.Geometry.ExactJson,
            revision.Geometry.GeometryHash,
            revision.ValidationEvidenceId,
            revision.LandRevisionId,
            revision.RequirementsRevisionId);

        return new AtomicMutationReceiptRecord
        {
            ProjectId = scope.ProjectId,
            PlanId = scope.PlanId,
            OperationId = scope.OperationId,
            Operation = AtomicReceiptOperation.CandidateApply,
            FingerprintProfileVersion = request.Mutation.FingerprintProfileVersion,
            Fingerprint = request.Mutation.Fingerprint.Value!,
            AuthenticatedActorId = scope.TrustedActorId,
            AuthorizationVersion = scope.AuthorizationVersion.Value,
            DurableOutcomeId = revision.RevisionId,
            OutcomePayloadVersion = PayloadVersion,
            OutcomePayloadJson = JsonSerializer.Serialize(payload, Json),
            RecordedAtUtc = recordedAtUtc,
        };
    }

    internal static M3CandidateApplyReceiptOutcome Read(
        AtomicMutationReceiptRecord receipt,
        CandidateApplyMutationRequest request)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        ArgumentNullException.ThrowIfNull(request);

        var scope = request.Scope;
        var expectation = new M3ReceiptExpectation(
            scope.ProjectId,
            scope.PlanId,
            scope.OperationId,
            AtomicReceiptOperation.CandidateApply,
            scope.TrustedActorId,
            scope.AuthorizationVersion.Value,
            request.Mutation.FingerprintProfileVersion,
            request.Mutation.Fingerprint);

        if (M3ReceiptIdentityGuard.Compare(
                expectation,
                request.Mutation.OperationId,
                AtomicReceiptOperation.CandidateApply,
                receipt) != M3ReceiptIdentityMatch.MetadataMatches ||
            receipt.OutcomePayloadVersion != PayloadVersion)
        {
            throw new InvalidDataException(
                "Candidate Apply receipt identity is unsupported or inconsistent.");
        }

        CandidateApplyReceiptPayload payload;
        try
        {
            payload = JsonSerializer.Deserialize<CandidateApplyReceiptPayload>(
                receipt.OutcomePayloadJson, Json)
                ?? throw new InvalidDataException(
                    "Candidate Apply receipt payload is missing.");
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException(
                "Candidate Apply receipt payload is invalid.", exception);
        }

        if (payload.Version != PayloadVersion ||
            !string.Equals(payload.Operation, "CandidateApply", StringComparison.Ordinal) ||
            payload.ProjectId != scope.ProjectId ||
            payload.PlanId != scope.PlanId ||
            payload.CandidateId != request.CandidateId ||
            !string.Equals(payload.State, "Applied", StringComparison.Ordinal) ||
            payload.RevisionId != receipt.DurableOutcomeId)
        {
            throw new InvalidDataException(
                "Candidate Apply receipt payload bindings are inconsistent.");
        }

        try
        {
            var geometry = FrozenGeometrySnapshot.Create(
                payload.GeometrySchemaVersion,
                payload.GeometryJson,
                payload.RevisionGeometryHash);
            var candidate = AtomicCandidatePayload.Create(
                payload.CandidateId,
                payload.ProjectId,
                payload.PlanId,
                CandidatePreviewStatus.Applied,
                payload.CandidateGeometryHash,
                payload.CandidateValidationEvidenceId);
            var revision = AtomicPlanRevisionPayload.Create(
                payload.RevisionId,
                payload.ProjectId,
                payload.PlanId,
                geometry,
                payload.RevisionValidationEvidenceId,
                payload.LandRevisionId,
                payload.RequirementsRevisionId);

            ValidateOutcome(request, candidate, revision);
            return new M3CandidateApplyReceiptOutcome(candidate, revision);
        }
        catch (ArgumentException exception)
        {
            throw new InvalidDataException(
                "Candidate Apply receipt outcome is invalid.", exception);
        }
    }

    private static void ValidateOutcome(
        CandidateApplyMutationRequest request,
        AtomicCandidatePayload candidate,
        AtomicPlanRevisionPayload revision)
    {
        var scope = request.Scope;
        var prepared = request.PreparedRevision;
        if (candidate.ProjectId != scope.ProjectId ||
            candidate.PlanId != scope.PlanId ||
            candidate.CandidateId != request.CandidateId ||
            candidate.State != CandidatePreviewStatus.Applied ||
            !string.Equals(candidate.GeometryHash,
                request.CandidateGeometryHash, StringComparison.Ordinal) ||
            candidate.ValidationEvidenceId != request.ValidationEvidenceId ||
            revision.ProjectId != scope.ProjectId ||
            revision.PlanId != scope.PlanId ||
            !string.Equals(revision.Geometry.ExactJson,
                prepared.Geometry.ExactJson, StringComparison.Ordinal) ||
            !string.Equals(revision.Geometry.SchemaVersion,
                prepared.Geometry.SchemaVersion, StringComparison.Ordinal) ||
            !string.Equals(revision.Geometry.GeometryHash,
                candidate.GeometryHash, StringComparison.Ordinal) ||
            revision.ValidationEvidenceId != candidate.ValidationEvidenceId ||
            revision.LandRevisionId != request.LandRevisionId ||
            revision.RequirementsRevisionId != request.RequirementsRevisionId)
        {
            throw new ArgumentException(
                "Candidate Apply receipt outcome does not match its mutation.",
                nameof(revision));
        }
    }

    private sealed record CandidateApplyReceiptPayload(
        [property: JsonPropertyName("version")] int Version,
        [property: JsonPropertyName("operation")] string Operation,
        [property: JsonPropertyName("projectId")] Guid ProjectId,
        [property: JsonPropertyName("planId")] Guid PlanId,
        [property: JsonPropertyName("candidateId")] Guid CandidateId,
        [property: JsonPropertyName("state")] string State,
        [property: JsonPropertyName("candidateGeometryHash")] string CandidateGeometryHash,
        [property: JsonPropertyName("candidateValidationEvidenceId")] Guid CandidateValidationEvidenceId,
        [property: JsonPropertyName("revisionId")] Guid RevisionId,
        [property: JsonPropertyName("geometrySchemaVersion")] string GeometrySchemaVersion,
        [property: JsonPropertyName("geometryJson")] string GeometryJson,
        [property: JsonPropertyName("revisionGeometryHash")] string RevisionGeometryHash,
        [property: JsonPropertyName("revisionValidationEvidenceId")] Guid RevisionValidationEvidenceId,
        [property: JsonPropertyName("landRevisionId")] Guid LandRevisionId,
        [property: JsonPropertyName("requirementsRevisionId")] Guid RequirementsRevisionId);
}
