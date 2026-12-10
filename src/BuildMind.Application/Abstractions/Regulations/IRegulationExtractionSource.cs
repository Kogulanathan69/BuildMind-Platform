namespace BuildMind.Application.Abstractions.Regulations;

/// <summary>
/// M7 internal client for triggering and fetching source-grounded candidate rule extractions from rag-service.
/// Candidates always arrive as unverified PENDING drafts (<c>LegalStatusVerified == false</c>, <c>Active == false</c>).
/// </summary>
public sealed record ExtractionDocumentSummary(
    string DocumentId,
    string DocumentName,
    string? DocumentSha256,
    string? Jurisdiction,
    string? Authority,
    bool Synthetic,
    int ChunkCount);

public sealed record ExtractionDocumentInventory(bool Synthetic, IReadOnlyList<ExtractionDocumentSummary> Documents);

public interface IRegulationExtractionClient
{
    Task<ExtractionJobPackage> StartExtractionAsync(string documentId, int maxCandidates, CancellationToken cancellationToken);
    Task<ExtractionJobPackage?> GetExtractionJobAsync(string externalJobId, CancellationToken cancellationToken);
    Task<ExtractionDocumentInventory> ListDocumentsAsync(CancellationToken cancellationToken) =>
        Task.FromResult(new ExtractionDocumentInventory(true, []));
}

public sealed record ExtractedMeasurement(double Value, string Unit);

public sealed record ExtractedConstraintSpec(string Operator, double Value, string Unit);

public sealed record ExtractedRuleSource(
    string? DocumentId,
    string DocumentName,
    string? DocumentSha256,
    int? PdfPage,
    string? PrintedPage,
    string? Clause,
    string? TableId,
    string? RowHeader,
    string? ColumnHeader,
    int? StartChar,
    int? EndChar,
    string OriginalText);

public sealed record ExtractedRuleCandidate(
    string RuleId,
    string Category,
    string RuleType,
    string Description,
    ExtractedConstraintSpec Constraint,
    ExtractedMeasurement OriginalMeasurement,
    string? JurisdictionId,
    string JurisdictionStatus,
    string? Zone,
    string? Authority,
    string? BuildingType,
    string ConditionsJson,
    string ExceptionsJson,
    string ConflictIdsJson,
    ExtractedRuleSource Source,
    string ExtractionMethod,
    bool Synthetic,
    bool RequiresManualReview,
    IReadOnlyList<string> Warnings);

public sealed record ExtractionJobPackage(
    string ExternalJobId,
    string DocumentId,
    string DocumentName,
    bool Synthetic,
    int PendingReviewCount,
    int QuarantinedCount,
    int ConflictCount,
    int DuplicateCount,
    string SummaryJson,
    IReadOnlyList<ExtractedRuleCandidate> Candidates);

public sealed record ExtractionJobView(
    Guid Id,
    string ExternalJobId,
    string DocumentId,
    string DocumentName,
    bool Synthetic,
    int CandidateCount,
    int QuarantinedCount,
    int ConflictCount,
    int DuplicateCount,
    Guid RequestedBy,
    DateTimeOffset CreatedAtUtc);

public sealed record RuleCandidateView(
    Guid Id,
    Guid JobId,
    string RuleKey,
    string Category,
    string RuleType,
    string Description,
    string Comparator,
    double NormalizedValue,
    string NormalizedUnit,
    double OriginalValue,
    string OriginalUnit,
    string? JurisdictionId,
    string JurisdictionStatus,
    string? Zone,
    string ConditionsJson,
    string ExceptionsJson,
    string ConflictIdsJson,
    string SourceDocumentId,
    string SourceDocumentName,
    int? SourcePdfPage,
    string? SourceClause,
    int? SourceStartChar,
    int? SourceEndChar,
    string SourceExcerpt,
    string ExtractionMethod,
    string ReviewStatus,
    bool LegalStatusVerified,
    bool Active,
    long Version,
    long RowVersion,
    Guid? ReviewedBy,
    DateTimeOffset? ReviewedAtUtc,
    string? ReviewReference,
    string? ReviewNote,
    DateTimeOffset UpdatedAtUtc);

public sealed record CorrectRuleCandidateCommand(
    string? Comparator,
    double? NormalizedValue,
    string? NormalizedUnit,
    string? JurisdictionId,
    string? Zone,
    string? ConditionsJson,
    string? ExceptionsJson,
    string? ReviewNote,
    long ExpectedRowVersion);

public enum RegulationReviewStatus { Success, NotFound, ValidationFailed, Conflict, Unavailable }

public sealed record RegulationReviewResult<T>(RegulationReviewStatus Status, T? Value = default, string? Code = null)
{
    public static RegulationReviewResult<T> Ok(T value) => new(RegulationReviewStatus.Success, value);
}

/// <summary>Human review, correction, verification, rejection, and proposal submission for extracted candidates.</summary>
public interface IRegulationRuleCandidateAdministration
{
    Task<RegulationReviewResult<(ExtractionJobView Job, IReadOnlyList<RuleCandidateView> Candidates)>> StartExtractionAsync(
        Guid actorId, string documentId, int maxCandidates, CancellationToken token);

    Task<ExtractionJobView?> GetExtractionJobAsync(Guid jobId, CancellationToken token);

    Task<IReadOnlyList<ExtractionJobView>> ListExtractionJobsAsync(int page, int pageSize, CancellationToken token) =>
        Task.FromResult<IReadOnlyList<ExtractionJobView>>([]);

    Task<IReadOnlyList<RuleCandidateView>> ListJobCandidatesAsync(Guid jobId, CancellationToken token) =>
        Task.FromResult<IReadOnlyList<RuleCandidateView>>([]);

    Task<RegulationReviewResult<(ExtractionJobView Job, IReadOnlyList<RuleCandidateView> Candidates)>> RetryExtractionJobAsync(
        Guid actorId, Guid jobId, int maxCandidates, CancellationToken token) =>
        Task.FromResult(new RegulationReviewResult<(ExtractionJobView, IReadOnlyList<RuleCandidateView>)>(RegulationReviewStatus.NotFound, Code: "NOT_FOUND"));

    Task<IReadOnlyList<RuleCandidateView>> ListCandidatesAsync(
        string? reviewStatus, string? jurisdiction, string? category, int page, int pageSize, CancellationToken token);

    Task<RuleCandidateView?> GetCandidateAsync(Guid candidateId, CancellationToken token);

    Task<RegulationReviewResult<RuleCandidateView>> CorrectCandidateAsync(
        Guid actorId, Guid candidateId, CorrectRuleCandidateCommand command, CancellationToken token);

    Task<RegulationReviewResult<RuleCandidateView>> VerifyCandidateAsync(
        Guid actorId, Guid candidateId, long expectedRowVersion, string reviewReference, string? note, CancellationToken token);

    Task<RegulationReviewResult<RuleCandidateView>> RejectCandidateAsync(
        Guid actorId, Guid candidateId, long expectedRowVersion, string reason, CancellationToken token);

    Task<RegulationReviewResult<Guid>> SubmitPublicationProposalAsync(
        Guid actorId, Guid candidateId, string constraintKey, string ruleSetVersion, string? note, CancellationToken token);
}
