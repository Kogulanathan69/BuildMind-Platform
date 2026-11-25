using System.Text.Json;
using BuildMind.Application.Features.PlanEditor.Editing;
using BuildMind.Application.Features.PlanEditor.Integration;
using BuildMind.Application.Features.PlanEditor.Versioning;
using BuildMind.Infrastructure.Persistence.Records.PlanEditor;

namespace BuildMind.Infrastructure.Persistence.Repositories.PlanEditor;

internal enum M3PersistedCandidateState
{
    Eligible,
    ExpiryReached,
    AlreadyApplied,
    AlreadyRejected,
    AlreadyExpired,
    BindingMismatch
}

/// <summary>
/// Trusted operation inputs that must match the locked persisted candidate.
/// This is persistence-local metadata, not a mutation response contract.
/// </summary>
internal sealed record M3PersistedCandidateExpectation(
    Guid ProjectId,
    Guid PlanId,
    Guid CandidateId,
    Guid TrustedActorId,
    Guid BaseRevisionId,
    Guid LandRevisionId,
    Guid RequirementsRevisionId,
    string GeometryHash,
    Guid ValidationId);

/// <summary>
/// Verifies exact persisted candidate identity, frozen evidence integrity and
/// lifecycle state after the candidate row has been locked. It does not
/// authorize, lock, mutate or disclose a candidate.
/// </summary>
internal static class M3PersistedCandidateGuard
{
    internal static M3PersistedCandidateState Evaluate(
        PlanEditCandidateRecord candidate,
        M3PersistedCandidateExpectation expected,
        DateTimeOffset authoritativeUtcNow)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        ArgumentNullException.ThrowIfNull(expected);

        ValidateExpectation(expected);
        ValidatePersistedIntegrity(candidate, authoritativeUtcNow);

        if (candidate.ProjectId != expected.ProjectId ||
            candidate.PlanId != expected.PlanId ||
            candidate.CandidateId != expected.CandidateId ||
            candidate.OwnerId != expected.TrustedActorId ||
            candidate.BaseRevisionId != expected.BaseRevisionId ||
            candidate.LandRevisionId != expected.LandRevisionId ||
            candidate.RequirementsRevisionId != expected.RequirementsRevisionId ||
            !string.Equals(candidate.GeometryHash, expected.GeometryHash,
                StringComparison.Ordinal) ||
            candidate.ValidationId != expected.ValidationId)
        {
            return M3PersistedCandidateState.BindingMismatch;
        }

        return candidate.Status switch
        {
            CandidatePreviewStatus.Pending =>
                CandidateExpiryBoundary.CanApplyOrReject(
                    authoritativeUtcNow, candidate.ExpiresAtUtc)
                    ? M3PersistedCandidateState.Eligible
                    : M3PersistedCandidateState.ExpiryReached,
            CandidatePreviewStatus.Applied =>
                M3PersistedCandidateState.AlreadyApplied,
            CandidatePreviewStatus.Rejected =>
                M3PersistedCandidateState.AlreadyRejected,
            CandidatePreviewStatus.Expired =>
                M3PersistedCandidateState.AlreadyExpired,
            _ => throw new InvalidDataException(
                "Persisted candidate has an unknown lifecycle state.")
        };
    }

    private static void ValidateExpectation(
        M3PersistedCandidateExpectation expected)
    {
        RequireIdentity(expected.ProjectId, nameof(expected.ProjectId));
        RequireIdentity(expected.PlanId, nameof(expected.PlanId));
        RequireIdentity(expected.CandidateId, nameof(expected.CandidateId));
        RequireIdentity(expected.TrustedActorId, nameof(expected.TrustedActorId));
        RequireIdentity(expected.BaseRevisionId, nameof(expected.BaseRevisionId));
        RequireIdentity(expected.LandRevisionId, nameof(expected.LandRevisionId));
        RequireIdentity(expected.RequirementsRevisionId,
            nameof(expected.RequirementsRevisionId));
        RequireIdentity(expected.ValidationId, nameof(expected.ValidationId));

        if (string.IsNullOrWhiteSpace(expected.GeometryHash))
            throw new ArgumentException(
                "Expected geometry hash is required.",
                nameof(expected.GeometryHash));
    }

    private static void ValidatePersistedIntegrity(
        PlanEditCandidateRecord candidate,
        DateTimeOffset authoritativeUtcNow)
    {
        RequirePersistedIdentity(candidate.ProjectId);
        RequirePersistedIdentity(candidate.PlanId);
        RequirePersistedIdentity(candidate.CandidateId);
        RequirePersistedIdentity(candidate.OwnerId);
        RequirePersistedIdentity(candidate.BaseRevisionId);
        RequirePersistedIdentity(candidate.LandRevisionId);
        RequirePersistedIdentity(candidate.RequirementsRevisionId);
        RequirePersistedIdentity(candidate.CommandId);
        RequirePersistedIdentity(candidate.ValidationId);

        if (string.IsNullOrWhiteSpace(candidate.GeometryJson) ||
            string.IsNullOrWhiteSpace(candidate.GeometryHash) ||
            string.IsNullOrWhiteSpace(candidate.ValidationGeometryHash) ||
            string.IsNullOrWhiteSpace(candidate.GeometrySchemaVersion) ||
            string.IsNullOrWhiteSpace(candidate.ValidatorVersion) ||
            string.IsNullOrWhiteSpace(candidate.RegulatoryEvidenceStatus))
        {
            throw new InvalidDataException(
                "Persisted candidate contains incomplete frozen evidence.");
        }

        string computedHash;
        try
        {
            computedHash = PlanRevisionService.ComputeGeometryHash(
                candidate.GeometryJson);
        }
        catch (Exception exception) when (
            exception is ArgumentException or JsonException)
        {
            throw new InvalidDataException(
                "Persisted candidate geometry cannot be verified.",
                exception);
        }

        if (!string.Equals(candidate.GeometryHash, computedHash,
                StringComparison.Ordinal) ||
            !string.Equals(candidate.ValidationGeometryHash,
                computedHash, StringComparison.Ordinal) ||
            !candidate.GeometryValid ||
            candidate.HasBlockingIssues)
        {
            throw new InvalidDataException(
                "Persisted candidate geometry or validation binding is invalid.");
        }

        var issueCodes = ReadIssueCodes(candidate.ValidationIssueCodesJson);

        try
        {
            _ = FrozenValidationEvidence.Create(
                candidate.ValidationId,
                candidate.ValidatorVersion,
                candidate.ValidationGeometryHash,
                candidate.LandRevisionId,
                candidate.RequirementsRevisionId,
                candidate.GeometryValid,
                candidate.RequirementsMatch,
                candidate.RegulatoryEvidenceStatus,
                candidate.HasBlockingIssues,
                candidate.ValidatedAtUtc,
                issueCodes);

            // This validates UTC microsecond precision and the approved exact
            // expiry boundary without duplicating its comparison semantics.
            _ = CandidateExpiryBoundary.CanApplyOrReject(
                authoritativeUtcNow, candidate.ExpiresAtUtc);
            _ = CandidateExpiryBoundary.CanApplyOrReject(
                candidate.CreatedAtUtc, candidate.ExpiresAtUtc);
        }
        catch (ArgumentException exception)
        {
            throw new InvalidDataException(
                "Persisted candidate evidence has invalid canonical values.",
                exception);
        }

        if (candidate.ExpiresAtUtc <= candidate.CreatedAtUtc)
            throw new InvalidDataException(
                "Persisted candidate expiry is not later than creation.");

        var appliedState = candidate.Status == CandidatePreviewStatus.Applied;
        if (appliedState != candidate.AppliedRevisionId.HasValue ||
            candidate.AppliedRevisionId == Guid.Empty)
        {
            throw new InvalidDataException(
                "Persisted candidate terminal-state binding is invalid.");
        }
    }

    private static string[] ReadIssueCodes(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            throw new InvalidDataException(
                "Persisted validation issue codes are missing.");

        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Array)
                throw new InvalidDataException(
                    "Persisted validation issue codes are not an array.");

            return document.RootElement.EnumerateArray()
                .Select(element => element.ValueKind == JsonValueKind.String
                    ? element.GetString()
                    : throw new InvalidDataException(
                        "Persisted validation issue code is not a string."))
                .Select(code => code ?? throw new InvalidDataException(
                    "Persisted validation issue code is null."))
                .ToArray();
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException(
                "Persisted validation issue codes are invalid JSON.",
                exception);
        }
    }

    private static void RequireIdentity(Guid value, string parameter)
    {
        if (value == Guid.Empty)
            throw new ArgumentException(
                "A non-empty expected identity is required.", parameter);
    }

    private static void RequirePersistedIdentity(Guid value)
    {
        if (value == Guid.Empty)
            throw new InvalidDataException(
                "Persisted candidate contains an empty identity.");
    }
}
