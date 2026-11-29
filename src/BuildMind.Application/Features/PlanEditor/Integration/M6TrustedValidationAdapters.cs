namespace BuildMind.Application.Features.PlanEditor.Integration;

/// <summary>
/// A server-owned attestation. It must originate from M2/M5/M7-approved providers and
/// the M6 validator, never from public request JSON. The authority must resolve a
/// single, unambiguous prepared candidate before returning an attestation.
/// </summary>
public sealed record M6TrustedValidationAttestation(
    Guid ProjectId,
    Guid PlanId,
    Guid CandidateId,
    Guid LandRevisionId,
    Guid RequirementsRevisionId,
    Guid ValidationId,
    string GeometryHash,
    string ConfirmedLandGeometryHash,
    string CoordinateFrameId,
    string ValidatorVersion,
    string Provenance,
    bool GeometryValid,
    bool? RequirementsMatch,
    string RegulatoryEvidenceStatus,
    string? RuleSetVersion,
    bool HasBlockingIssues,
    DateTimeOffset ValidatedAtUtc,
    string? FreshnessPolicyVersion,
    DateTimeOffset? FreshUntilUtc,
    bool Revoked);

public enum M6AuthoritativeEvidenceDecision { Verified, Unavailable, Rejected }

/// <summary>
/// M3/M4/M6 composition boundary, not an implementation of persistent authority.
/// FindUniqueAsync MUST return null on zero or multiple matches. It MUST NOT infer
/// candidate ID from geometry hash. A secure implementation requires a trusted
/// prepared-candidate context and independently generated evidence ID.
/// </summary>
public interface IM6TrustedValidationAuthority
{
    Task<M6TrustedValidationAttestation?> FindUniqueAsync(
        Guid projectId, Guid planId, string exactGeometryHash, CancellationToken cancellationToken);

    Task<M6TrustedValidationAttestation?> FindByValidationIdAsync(
        Guid projectId, Guid planId, Guid validationId, CancellationToken cancellationToken);

    /// <summary>
    /// Re-read authoritative M2/M5/M7 revisions and validator provenance, revocation,
    /// and the approved freshness policy. No client-supplied flags count as proof.
    /// Final transaction-time recheck remains M4's responsibility.
    /// </summary>
    Task<M6AuthoritativeEvidenceDecision> VerifyCurrentlyApplicableAsync(
        M6TrustedValidationAttestation attestation, CancellationToken cancellationToken);
}
