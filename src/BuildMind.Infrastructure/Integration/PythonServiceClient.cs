using BuildMind.Infrastructure.Configuration;
using Microsoft.Extensions.Options;

namespace BuildMind.Infrastructure.Integration;

/// <summary>
/// Typed client for the private Python FastAPI service (BE-M4-D05). Only routes that exist in the repository are
/// exposed: <c>GET /health</c> (<c>python-services/app/main.py</c>). Feature routes (survey, land, generation,
/// validation, plan editor) are owned by M2/M3/M6 and are added here only once their contracts exist; nothing is
/// invented.
/// </summary>
public sealed class PythonServiceClient(HttpClient http, IOptions<ServicesOptions> options, InternalServiceBulkhead bulkhead)
    : InternalServiceClient(http, options.Value.Python, DependencyName, DefaultMaxResponseBytes, bulkhead)
{
    public const string DependencyName = "python";

    /// <summary>Confirmed liveness contract: <c>{"service":"buildmind-python","status":"ok"}</c>.</summary>
    public async Task CheckHealthAsync(CancellationToken cancellationToken) =>
        await GetJsonAsync<PythonHealthResponse>(
                "health",
                health => health.Service == "buildmind-python" && health.Status == "ok",
                cancellationToken)
            .ConfigureAwait(false);

    /// <summary>
    /// Calls the private, server-resolved M6 validation route. The request carries identities and the caller's exact
    /// known hash only; geometry bytes and success flags are never accepted from the public request path.
    /// No production endpoint or mutation service is registered by this adapter.
    /// </summary>
    public Task<M6ValidationEvidenceResponse> ValidatePlanAsync(
        Guid projectId,
        Guid planId,
        Guid candidateId,
        string exactGeometryHash,
        Guid expectedLandRevisionId,
        Guid expectedRequirementsRevisionId,
        string expectedCoordinateFrameId,
        string expectedLandGeometryHash,
        CancellationToken cancellationToken)
    {
        if (projectId == Guid.Empty || planId == Guid.Empty || candidateId == Guid.Empty ||
            expectedLandRevisionId == Guid.Empty || expectedRequirementsRevisionId == Guid.Empty)
            throw new ArgumentException("Validation identities must be non-empty.");
        if (!IsCanonicalGeometryHash(exactGeometryHash))
            throw new ArgumentException("A canonical exact geometry hash is required.", nameof(exactGeometryHash));
        if (string.IsNullOrWhiteSpace(expectedCoordinateFrameId) || expectedCoordinateFrameId.Length > 128)
            throw new ArgumentException("A bounded coordinate frame identity is required.", nameof(expectedCoordinateFrameId));
        if (!IsCanonicalGeometryHash(expectedLandGeometryHash))
            throw new ArgumentException("A canonical land geometry hash is required.", nameof(expectedLandGeometryHash));

        var request = new M6ValidationRequest(projectId, planId, candidateId, exactGeometryHash);
        return PostJsonAsync<M6ValidationRequest, M6ValidationEvidenceResponse>(
            "plans/validate",
            request,
            response => IsValidEvidence(
                response, request, expectedLandRevisionId, expectedRequirementsRevisionId,
                expectedCoordinateFrameId, expectedLandGeometryHash),
            cancellationToken);
    }

    private static bool IsValidEvidence(
        M6ValidationEvidenceResponse response,
        M6ValidationRequest request,
        Guid expectedLandRevisionId,
        Guid expectedRequirementsRevisionId,
        string expectedCoordinateFrameId,
        string expectedLandGeometryHash)
    {
        if (response.ValidationId == Guid.Empty ||
            response.ProjectId != request.ProjectId ||
            response.PlanId != request.PlanId ||
            response.CandidateId != request.CandidateId ||
            response.LandRevisionId != expectedLandRevisionId ||
            response.RequirementsRevisionId != expectedRequirementsRevisionId ||
            !string.Equals(response.CoordinateFrameId, expectedCoordinateFrameId, StringComparison.Ordinal) ||
            !string.Equals(response.ConfirmedLandGeometryHash, expectedLandGeometryHash, StringComparison.Ordinal) ||
            !string.Equals(response.GeometryHash, request.GeometryHash, StringComparison.Ordinal) ||
            !string.Equals(response.ValidatorVersion, "m6-plan-geometry/1", StringComparison.Ordinal) ||
            !string.Equals(response.Provenance, "SERVER_RESOLVED_EXACT_UTF8_GEOMETRY", StringComparison.Ordinal) ||
            response.ValidatedAtUtc.Offset != TimeSpan.Zero || response.ValidatedAtUtc.Ticks % 10 != 0 ||
            response.Diagnostics is null || response.Diagnostics.Count > 1_000 ||
            response.ValidationIssueCodes is null || response.ValidationIssueCodes.Count > 1_000 ||
            response.FreshnessPolicyVersion is not null || response.FreshUntilUtc is not null)
            return false;

        var diagnostics = response.Diagnostics!;
        if (diagnostics.Any(item => item is null || !IsIssueCode(item.Code) ||
            item.Severity is not ("CRITICAL" or "WARNING") || string.IsNullOrWhiteSpace(item.Message)))
            return false;
        var expectedCodes = diagnostics.Select(item => item!.Code!).Distinct(StringComparer.Ordinal).ToArray();
        if (!expectedCodes.SequenceEqual(response.ValidationIssueCodes!, StringComparer.Ordinal) ||
            response.HasBlockingIssues != diagnostics.Any(item => item!.Severity == "CRITICAL"))
            return false;
        if (response.RegulatoryEvidenceStatus is not ("MISSING" or "UNVERIFIED" or "CONFLICTING" or "REVIEWED") ||
            response.RegulatoryEvidenceStatus == "REVIEWED" && string.IsNullOrWhiteSpace(response.RuleSetVersion))
            return false;
        if (!response.HasBlockingIssues &&
            (response.GeometryValid is not true || response.RequirementsMatch is not true ||
             response.RegulatoryEvidenceStatus != "REVIEWED"))
            return false;
        return true;
    }

    private static bool IsCanonicalGeometryHash(string? value) =>
        value is { Length: 71 } && value.StartsWith("sha256:", StringComparison.Ordinal) &&
        value.AsSpan(7).IndexOfAnyExcept("0123456789abcdef") < 0;

    private static bool IsIssueCode(string? value) =>
        value is { Length: > 0 and <= 80 } && char.IsAsciiLetterUpper(value[0]) &&
        value.All(character => char.IsAsciiLetterUpper(character) || char.IsDigit(character) || character == '_');

    public sealed record PythonHealthResponse(string? Service, string? Status);

    public sealed record M6ValidationRequest(
        Guid ProjectId, Guid PlanId, Guid CandidateId, string GeometryHash);

    public sealed record M6ValidationEvidenceResponse(
        Guid ProjectId,
        Guid PlanId,
        Guid CandidateId,
        Guid LandRevisionId,
        Guid RequirementsRevisionId,
        Guid ValidationId,
        string? CoordinateFrameId,
        string? ConfirmedLandGeometryHash,
        string? GeometryHash,
        bool? GeometryValid,
        bool? RequirementsMatch,
        string? RegulatoryEvidenceStatus,
        bool HasBlockingIssues,
        string? ValidatorVersion,
        string? RuleSetVersion,
        DateTimeOffset ValidatedAtUtc,
        IReadOnlyList<M6ValidationDiagnostic?>? Diagnostics,
        IReadOnlyList<string>? ValidationIssueCodes,
        string? Provenance,
        string? FreshnessPolicyVersion,
        DateTimeOffset? FreshUntilUtc);

    public sealed record M6ValidationDiagnostic(
        string? Code,
        string? Severity,
        string? Message,
        string? Path,
        IReadOnlyList<Guid>? RelatedEntityIds,
        IReadOnlyList<string>? SourceReferenceIds);
}
