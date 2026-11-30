using BuildMind.Application.Features.PlanEditor.Contracts;
using BuildMind.Application.Features.PlanEditor.Editing;
using BuildMind.Application.Features.PlanEditor.Integration;
using BuildMind.Application.Features.PlanEditor.Versioning;

namespace BuildMind.Infrastructure.Integration;

/// <summary>
/// Conservative, opt-in M3 adapter. This adapter does not provide its own trusted
/// repository or Python transport. Without an approved IM6TrustedValidationAuthority
/// registration it must not be activated. No freshness duration is invented.
/// </summary>
public sealed class M6TrustedValidationAdapter(
    IM6TrustedValidationAuthority authority,
    TimeProvider clock) : ICandidateValidationEvidenceSource, IPlanValidationEvidenceVerifier
{
    public async Task<PlanValidationReferenceDto?> GetAsync(
        Guid projectId, Guid planId, string exactGeometryHash,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(authority);
        ArgumentNullException.ThrowIfNull(clock);
        cancellationToken.ThrowIfCancellationRequested();
        if (projectId == Guid.Empty || planId == Guid.Empty || !IsCanonicalHash(exactGeometryHash))
            return null;

        var evidence = await authority.FindUniqueAsync(
            projectId, planId, exactGeometryHash, cancellationToken);
        if (!IsAcceptable(evidence, projectId, planId, exactGeometryHash))
            return null;

        if (await authority.VerifyCurrentlyApplicableAsync(evidence!, cancellationToken)
            != M6AuthoritativeEvidenceDecision.Verified)
            return null;

        return ToReference(evidence!);
    }

    public async Task<ValidationEvidenceStatus> VerifyAsync(
        Guid projectId, Guid planId, PlanValidationReferenceDto evidence,
        string exactGeometryHash, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(authority);
        ArgumentNullException.ThrowIfNull(clock);
        cancellationToken.ThrowIfCancellationRequested();
        if (projectId == Guid.Empty || planId == Guid.Empty || evidence is null ||
            evidence.ValidationId == Guid.Empty || !IsCanonicalHash(exactGeometryHash) ||
            !string.Equals(evidence.GeometryHash, exactGeometryHash, StringComparison.Ordinal))
            return ValidationEvidenceStatus.Rejected;

        var record = await authority.FindByValidationIdAsync(
            projectId, planId, evidence.ValidationId, cancellationToken);
        if (record is null) return ValidationEvidenceStatus.Unavailable;
        if (!IsAcceptable(record, projectId, planId, exactGeometryHash) ||
            !MatchesReference(record, evidence))
            return ValidationEvidenceStatus.Rejected;

        return (await authority.VerifyCurrentlyApplicableAsync(record, cancellationToken)) switch
        {
            M6AuthoritativeEvidenceDecision.Verified => ValidationEvidenceStatus.Verified,
            M6AuthoritativeEvidenceDecision.Unavailable => ValidationEvidenceStatus.Unavailable,
            _ => ValidationEvidenceStatus.Rejected
        };
    }

    private bool IsAcceptable(M6TrustedValidationAttestation? record,
        Guid projectId, Guid planId, string exactGeometryHash)
    {
        if (record is null || record.ProjectId != projectId || record.PlanId != planId ||
            record.CandidateId == Guid.Empty || record.LandRevisionId == Guid.Empty ||
            record.RequirementsRevisionId == Guid.Empty || record.ValidationId == Guid.Empty ||
            !string.Equals(record.GeometryHash, exactGeometryHash, StringComparison.Ordinal) ||
            !IsCanonicalHash(record.ConfirmedLandGeometryHash) ||
            string.IsNullOrWhiteSpace(record.CoordinateFrameId) ||
            record.CoordinateFrameId.Length > 128 || record.Revoked ||
            !string.Equals(record.ValidatorVersion, "m6-plan-geometry/1", StringComparison.Ordinal) ||
            !string.Equals(record.Provenance, "SERVER_RESOLVED_EXACT_UTF8_GEOMETRY", StringComparison.Ordinal) ||
            !record.GeometryValid || record.RequirementsMatch is not true || record.HasBlockingIssues ||
            !string.Equals(record.RegulatoryEvidenceStatus, "REVIEWED", StringComparison.Ordinal) ||
            string.IsNullOrWhiteSpace(record.RuleSetVersion) ||
            string.IsNullOrWhiteSpace(record.FreshnessPolicyVersion) ||
            record.FreshnessPolicyVersion.Length > 128 ||
            record.ValidatedAtUtc.Offset != TimeSpan.Zero ||
            record.FreshUntilUtc is null || record.FreshUntilUtc.Value.Offset != TimeSpan.Zero)
            return false;

        var now = clock.GetUtcNow();
        return record.ValidatedAtUtc <= now &&
               record.FreshUntilUtc.Value > now &&
               record.FreshUntilUtc.Value > record.ValidatedAtUtc;
    }

    private static bool IsCanonicalHash(string? value) =>
        value is { Length: 71 } && value.StartsWith("sha256:", StringComparison.Ordinal) &&
        value.AsSpan(7).IndexOfAnyExcept("0123456789abcdef") < 0;

    private static PlanValidationReferenceDto ToReference(M6TrustedValidationAttestation record) => new()
    {
        ValidationId = record.ValidationId,
        ValidatorVersion = record.ValidatorVersion,
        GeometryHash = record.GeometryHash,
        GeometryValid = record.GeometryValid,
        RequirementsMatch = record.RequirementsMatch,
        RegulatoryEvidenceStatus = record.RegulatoryEvidenceStatus,
        HasBlockingIssues = record.HasBlockingIssues,
        ValidatedAtUtc = record.ValidatedAtUtc
    };

    private static bool MatchesReference(M6TrustedValidationAttestation record,
        PlanValidationReferenceDto reference) =>
        reference.ValidationId == record.ValidationId &&
        string.Equals(reference.ValidatorVersion, record.ValidatorVersion, StringComparison.Ordinal) &&
        string.Equals(reference.GeometryHash, record.GeometryHash, StringComparison.Ordinal) &&
        reference.GeometryValid == record.GeometryValid &&
        reference.RequirementsMatch == record.RequirementsMatch &&
        string.Equals(reference.RegulatoryEvidenceStatus, record.RegulatoryEvidenceStatus, StringComparison.Ordinal) &&
        reference.HasBlockingIssues == record.HasBlockingIssues &&
        reference.ValidatedAtUtc.Equals(record.ValidatedAtUtc) &&
        reference.ValidatedAtUtc.Offset == record.ValidatedAtUtc.Offset;
}
