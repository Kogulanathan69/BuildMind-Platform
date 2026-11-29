namespace BuildMind.Infrastructure.Persistence.Records.Administration;

/// <summary>Row of <c>principal_roles</c>: one row per (user, role); revocation keeps the row (history).</summary>
internal sealed class PrincipalRoleRecord
{
    public Guid Id { get; init; }
    public Guid UserId { get; init; }
    public required string Role { get; init; }
    public bool IsActive { get; set; }
    public Guid? GrantedBy { get; set; }
    public DateTimeOffset GrantedAtUtc { get; set; }
    public Guid? RevokedBy { get; set; }
    public DateTimeOffset? RevokedAtUtc { get; set; }
}

/// <summary>Row of <c>staff_profiles</c>: delegated staff module scope with a version for optimistic concurrency.</summary>
internal sealed class StaffProfileRecord
{
    public const int ModulesMaxLength = 512;
    public Guid UserId { get; init; }
    public required string ModulesCsv { get; set; }
    public long ScopeVersion { get; set; }
    public Guid CreatedBy { get; init; }
    public DateTimeOffset CreatedAtUtc { get; init; }
}

/// <summary>Row of <c>admin_audit_events</c>: append-only, SHA-256 hash chained (tamper evident).</summary>
internal sealed class AdminAuditEventRecord
{
    public long Sequence { get; init; }
    public Guid? ActorId { get; init; }
    public required string Action { get; init; }
    public required string TargetType { get; init; }
    public string? TargetId { get; init; }
    public string? Purpose { get; init; }
    public required string DetailsJson { get; init; }
    public DateTimeOffset OccurredAtUtc { get; init; }
    public required string PreviousHash { get; init; }
    public required string Hash { get; init; }
}

/// <summary>Single-row <c>admin_audit_chain_head</c>; locked FOR UPDATE to serialise appends (always the LAST lock taken).</summary>
internal sealed class AdminAuditChainHeadRecord
{
    public int Id { get; init; }
    public long LastSequence { get; set; }
    public required string LastHash { get; set; }
}

/// <summary>Row of <c>staff_change_proposals</c> (09-ADMIN pending change queue).</summary>
internal sealed class StaffChangeProposalRecord
{
    public const int PayloadMaxBytes = 64 * 1024;
    public Guid Id { get; init; }
    public required string Module { get; init; }
    public required string TargetType { get; init; }
    public required string TargetKey { get; init; }
    public required string ChangeType { get; init; }
    public long? BaseVersion { get; init; }
    public required string PayloadJson { get; init; }
    public required string Status { get; set; }
    public Guid ProposedBy { get; init; }
    public DateTimeOffset ProposedAtUtc { get; init; }
    public Guid? ReviewedBy { get; set; }
    public DateTimeOffset? ReviewedAtUtc { get; set; }
    public string? ReviewNote { get; set; }
    public long RowVersion { get; set; }
}

internal sealed class StaffTaskRecord
{
    public Guid Id { get; init; }
    public required string Title { get; init; }
    public string? Description { get; init; }
    public required string Module { get; init; }
    public Guid? ProjectId { get; init; }
    public Guid AssignedTo { get; init; }
    public Guid CreatedBy { get; init; }
    public required string Status { get; set; }
    public long Version { get; set; }
    public DateTimeOffset CreatedAtUtc { get; init; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
}

internal sealed class StaffTaskNoteRecord
{
    public Guid Id { get; init; }
    public Guid TaskId { get; init; }
    public Guid AuthorId { get; init; }
    public required string Kind { get; init; }
    public required string Body { get; init; }
    public DateTimeOffset CreatedAtUtc { get; init; }
}

/// <summary>Row of <c>account_security</c>: email verification state and a single outstanding hashed code.</summary>
internal sealed class AccountSecurityRecord
{
    public Guid UserId { get; init; }
    public DateTimeOffset? EmailVerifiedAtUtc { get; set; }
    public string? VerificationCodeHash { get; set; }
    public DateTimeOffset? VerificationExpiresAtUtc { get; set; }
}

/// <summary>Row of <c>security_events</c>: per-user security history (no secrets, no tokens).</summary>
internal sealed class SecurityEventRecord
{
    public Guid Id { get; init; }
    public Guid UserId { get; init; }
    public required string Kind { get; init; }
    public DateTimeOffset OccurredAtUtc { get; init; }
    public required string DetailsJson { get; init; }
}

/// <summary>Row of <c>requirement_catalogue_versions</c>: versioned product catalogue (not building regulations).</summary>
internal sealed class RequirementCatalogueVersionRecord
{
    public required string Version { get; init; }
    public required string Status { get; set; }
    public required string Provenance { get; init; }
    public required string DocumentJson { get; init; }
    public DateTimeOffset? EffectiveFromUtc { get; set; }
    public long RowVersion { get; set; }
    public Guid CreatedBy { get; init; }
    public DateTimeOffset CreatedAtUtc { get; init; }
    public Guid? PublishedBy { get; set; }
    public DateTimeOffset? PublishedAtUtc { get; set; }
    public DateTimeOffset? RetiredAtUtc { get; set; }
}

/// <summary>Row of <c>architect_profiles</c>: persistent directory entry bound to an ARCHITECT user account.</summary>
internal sealed class ArchitectProfileRecord
{
    public Guid RecipientId { get; init; }
    public Guid UserId { get; init; }
    public required string DisplayName { get; set; }
    public string? RegistrationNumber { get; set; }
    public required string VerificationStatus { get; set; }
    public string? VerificationReference { get; set; }
    public Guid? VerifiedBy { get; set; }
    public DateTimeOffset? VerifiedAtUtc { get; set; }
    public bool IsListed { get; set; }
    public bool AcceptingRequests { get; set; }
    public long RowVersion { get; set; }
    public DateTimeOffset CreatedAtUtc { get; init; }
}

/// <summary>Row of <c>architect_request_responses</c>: the architect's accept/decline (M5 request state is untouched).</summary>
internal sealed class ArchitectResponseRecord
{
    public Guid RequestId { get; init; }
    public Guid RecipientId { get; init; }
    public required string Decision { get; init; }
    public string? Note { get; init; }
    public Guid RespondedBy { get; init; }
    public DateTimeOffset RespondedAtUtc { get; init; }
}

internal sealed class ArchitectFeedbackRecord
{
    public Guid Id { get; init; }
    public Guid RequestId { get; init; }
    public Guid AuthorId { get; init; }
    public required string Kind { get; init; }
    public required string Body { get; init; }
    public DateTimeOffset CreatedAtUtc { get; init; }
}

internal sealed class NotificationRecord
{
    public Guid Id { get; init; }
    public Guid UserId { get; init; }
    public required string Kind { get; init; }
    public required string Title { get; init; }
    public required string Body { get; init; }
    public string? Link { get; init; }
    public DateTimeOffset CreatedAtUtc { get; init; }
    public DateTimeOffset? ReadAtUtc { get; set; }
}

/// <summary>Row of <c>outbox_messages</c>: durable at-least-once side effects (email), deduplicated by key.</summary>
internal sealed class OutboxMessageRecord
{
    public Guid Id { get; init; }
    public required string Kind { get; init; }
    public Guid RecipientUserId { get; init; }
    public required string Subject { get; init; }
    public required string Body { get; init; }
    public required string Status { get; set; }
    public int Attempts { get; set; }
    public DateTimeOffset NextAttemptAtUtc { get; set; }
    public DateTimeOffset CreatedAtUtc { get; init; }
    public DateTimeOffset? SentAtUtc { get; set; }
    public string? LastErrorCode { get; set; }
    public required string DedupeKey { get; init; }
}

internal sealed class NotificationPreferenceRecord
{
    public Guid UserId { get; init; }
    public bool EmailEnabled { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
}

internal sealed class SystemPolicyRecord
{
    public const int ValueMaxBytes = 16 * 1024;
    public required string Key { get; init; }
    public required string ValueJson { get; set; }
    public long Version { get; set; }
    public Guid? UpdatedBy { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
}

/// <summary>Row of <c>regulatory_constraint_sets</c>: admin-approved staff regulatory constraint proposals.</summary>
internal sealed class RegulatoryConstraintSetRecord
{
    public const int DocumentMaxBytes = 64 * 1024;
    public Guid Id { get; init; }
    public required string ConstraintKey { get; init; }
    public required string Jurisdiction { get; set; }
    public required string RuleSetVersion { get; set; }
    public required string Status { get; set; }
    public required string DocumentJson { get; set; }
    public required string Provenance { get; set; }
    public long Version { get; set; }
    public Guid ApprovedBy { get; set; }
    public DateTimeOffset ApprovedAtUtc { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
}

/// <summary>Row of <c>regulation_extraction_jobs</c>: offline/internal candidate rule extraction runs.</summary>
internal sealed class RegulationExtractionJobRecord
{
    public Guid Id { get; init; }
    public required string ExternalJobId { get; init; }
    public required string DocumentId { get; init; }
    public required string DocumentName { get; set; }
    public bool Synthetic { get; set; }
    public int CandidateCount { get; set; }
    public int QuarantinedCount { get; set; }
    public int ConflictCount { get; set; }
    public int DuplicateCount { get; set; }
    public required string SummaryJson { get; set; }
    public Guid RequestedBy { get; init; }
    public DateTimeOffset CreatedAtUtc { get; init; }
}

/// <summary>Row of <c>regulation_rule_candidates</c>: unapproved/reviewed candidate regulations awaiting human sign-off.</summary>
internal sealed class RegulationRuleCandidateRecord
{
    public Guid Id { get; init; }
    public Guid JobId { get; init; }
    public required string RuleKey { get; init; }
    public required string Category { get; init; }
    public required string RuleType { get; init; }
    public required string Description { get; set; }
    public required string Comparator { get; set; }
    public double NormalizedValue { get; set; }
    public required string NormalizedUnit { get; set; }
    public double OriginalValue { get; init; }
    public required string OriginalUnit { get; init; }
    public string? JurisdictionId { get; set; }
    public required string JurisdictionStatus { get; set; }
    public string? Zone { get; set; }
    public required string ConditionsJson { get; set; }
    public required string ExceptionsJson { get; set; }
    public required string ConflictIdsJson { get; set; }
    public required string SourceDocumentId { get; init; }
    public required string SourceDocumentName { get; init; }
    public int? SourcePdfPage { get; init; }
    public string? SourceClause { get; init; }
    public int? SourceStartChar { get; init; }
    public int? SourceEndChar { get; init; }
    public required string SourceExcerpt { get; init; }
    public required string ExtractionMethod { get; init; }
    public required string ReviewStatus { get; set; }
    public bool LegalStatusVerified { get; set; }
    public bool Active { get; set; }
    public long Version { get; set; }
    public long RowVersion { get; set; }
    public Guid? ReviewedBy { get; set; }
    public DateTimeOffset? ReviewedAtUtc { get; set; }
    public string? ReviewReference { get; set; }
    public string? ReviewNote { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
}
