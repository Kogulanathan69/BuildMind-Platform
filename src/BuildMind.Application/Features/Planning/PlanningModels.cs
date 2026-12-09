using BuildMind.Application.Features.Generation.Contracts;
using BuildMind.Application.Features.PlanEditor.Contracts;
using BuildMind.Application.Features.PlanEditor.Versioning;

namespace BuildMind.Application.Features.Planning;

/// <summary>
/// Captain planning workflow (land boundary, generation jobs, candidate persistence). Development-only composition;
/// production activation is NOT approved. Wire contracts to the Python service are the existing M6 drafts
/// (<see cref="GenerationInputDto"/> / <see cref="GenerationResultDto"/>), unchanged.
/// </summary>
public static class PlanningSchemas
{
    public const string MetricLand = "metric-land/0.1-draft";
    public const string EvidenceModeNone = "none";
    public const string EvidenceModeSynthetic = "synthetic-fixture";
    public const string EvidenceModeRag = "rag-constraints";

    /// <summary>Recorded on plan validation evidence produced from synthetic setbacks; never "REVIEWED".</summary>
    public const string SyntheticEvidenceStatus = "SYNTHETIC_FIXTURE";
    public const string UnverifiedEvidenceStatus = "UNVERIFIED";
}

public enum PlanningStatus
{
    Success,
    Unauthenticated,
    NotFound,
    ValidationFailed,
    Conflict,
    StaleInputs,
    InputsMissing,
    GenerationInProgress,
    GenerationUnsuccessful,
    PolicyUnavailable,
    DependencyUnavailable,
    DependencyTimeout,
}

public sealed record PlanningResult<T>(PlanningStatus Status, T? Value = default, string? Code = null,
    IReadOnlyList<DiagnosticDto>? Diagnostics = null)
{
    public static PlanningResult<T> Ok(T value) => new(PlanningStatus.Success, value);
}

public enum ProtectedWriteStatus { Written, Denied, Conflict }

/// <summary>Immutable, user-confirmed land boundary in a local metric frame. Survey link is provenance only.</summary>
public sealed record LandRevision(
    Guid Id, Guid ProjectId, long RevisionNumber, MetricLandDto Land, double AreaM2, int EdgeCount,
    Guid? SurveyId, Guid CreatedBy, DateTimeOffset CreatedAtUtc, string? FrameJson = null, string? GeometryDigest = null,
    double? PerimeterM = null,
    BuildMind.Domain.ValueObjects.Land.LandLocation? Location = null,
    BuildMind.Domain.ValueObjects.ReportedLandArea? ReportedArea = null,
    string? MeasurementBasis = null);

/// <summary>
/// How the metric scale of a confirmed boundary was established. Null means not stated (earlier revisions and
/// sources that carry no scale step). ESTIMATED_* bases are preliminary planning estimates, never verified measurements.
/// </summary>
public static class LandMeasurementBasis
{
    public const string VerifiedDistances = "VERIFIED_DISTANCES";
    public const string EstimatedFromReportedArea = "ESTIMATED_FROM_REPORTED_AREA";
    public const string EstimatedFromStatedScale = "ESTIMATED_FROM_STATED_SCALE";

    public static bool IsKnown(string? value) =>
        value is VerifiedDistances or EstimatedFromReportedArea or EstimatedFromStatedScale;

    public static bool IsEstimated(string? value) => value is EstimatedFromReportedArea or EstimatedFromStatedScale;

    public const string EstimatedNotice =
        "Preliminary planning estimate: the scale of this boundary was estimated, not independently verified. " +
        "It must not be used for regulatory compliance or construction.";
}

public enum GenerationJobStatus { Running, Succeeded, Failed, Queued }

public sealed record GenerationWorkItem(
    Guid ProjectId,
    Guid JobId,
    Guid ActorId,
    long AuthorizationVersion,
    GenerationInputDto Input,
    bool SyntheticReviewedSetbacks,
    ApplicableRegulatoryConstraintsDto? ApplicableConstraints = null,
    long? SessionVersion = null);

public interface IGenerationJobQueue
{
    void Enqueue(GenerationWorkItem item);
    IAsyncEnumerable<GenerationWorkItem> ReadAllAsync(CancellationToken cancellationToken);
}

public sealed record GenerationJob(
    Guid Id, Guid ProjectId, Guid RequestedBy, string IdempotencyKey, Guid LandRevisionId,
    Guid RequirementsRevisionId, GenerationJobStatus Status, string? Outcome, string? ReasonCode,
    string? AlgorithmVersion, string EvidenceMode, int Seed, DateTimeOffset CreatedAtUtc,
    DateTimeOffset? CompletedAtUtc, IReadOnlyList<DiagnosticDto> Diagnostics, string? EvidencePackId = null,
    string? QueuedWorkJson = null);

/// <summary>One validated alternative, persisted exactly as generated (M3 draft geometry + M6 metadata).</summary>
public sealed record GenerationCandidate(
    Guid Id, Guid JobId, Guid ProjectId, int Ordinal, PlanGeometryDto Geometry, string GeometryJson,
    string GeometryHash, AlternativeMetricsDto Metrics, ValidationResultDto Validation, string DiversitySignature,
    DateTimeOffset CreatedAtUtc);

public sealed record LandCheckResult(bool Valid, string Code, double? AreaM2, int? EdgeCount);

public sealed record PlanCheckRequest(
    Guid ProjectId, Guid LandRevisionId, MetricLandDto Land, IReadOnlyList<double>? SetbackDistancesM,
    IReadOnlyDictionary<string, int>? ExpectedRoomCounts, PlanGeometryDto Geometry,
    string GeometryJson, string GeometryHash,
    ApplicableRegulatoryConstraintsDto? ApplicableConstraints = null);

public sealed record ApplicableRegulatoryConstraintsDto(
    string? JurisdictionId,
    string? ConstraintSetVersion,
    bool LegalStatusVerified = false,
    double? MaxPlotCoveragePercent = null,
    double? MaxFloorAreaRatio = null,
    double? MaxBuildingHeightM = null,
    double? AssumedFloorHeightM = null,
    int? MaxFloors = null,
    double? MinPlotAreaM2 = null,
    double? MinStaircaseWidthM = null,
    int? MinParkingSpaces = null,
    // The validator takes these lists or nothing: an explicit null is refused.
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyDictionary<string, double>? MinRoomAreasM2 = null,
    bool RequireNaturalLightingWindow = false,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyList<string>? UnresolvedCategories = null);

public sealed record ResolvedRegulatoryProfile(
    ApplicableRegulatoryConstraintsDto? Constraints,
    IReadOnlyList<double>? MappedEdgeSetbacksM,
    string? RuleSetVersion);

public interface IApplicableRegulatoryConstraintResolver
{
    Task<ResolvedRegulatoryProfile> ResolveAsync(Guid projectId, LandRevision land, GenerationPolicy? policy, CancellationToken cancellationToken,
        int floorCount = 1);
}

public sealed record D06RoomBreakdownDto(string RoomType, int Count, double TotalAreaM2);

public sealed record D06AlternativeComparisonDto(
    Guid AlternativeId,
    Guid CandidatePlanId,
    string D05GeometryJsonSha256,
    string D06ProjectionHash,
    double SupportedAreaM2,
    double TotalFloorAreaM2,
    int RoomCount,
    int WallCount,
    int OpeningCount,
    IReadOnlyList<D06RoomBreakdownDto> RoomBreakdown);

public sealed record PlanComparisonResultDto(
    string SchemaVersion,
    Guid JobId,
    Guid ProjectId,
    Guid LandRevisionId,
    Guid RequirementsRevisionId,
    IReadOnlyList<D06AlternativeComparisonDto> Alternatives);

public sealed record PlanCheckResult(
    bool GeometryValid, bool? RequirementsMatch, string ValidatorVersion, IReadOnlyList<DiagnosticDto> Diagnostics);

/// <summary>Operator-supplied, synthetic, development-only generation policy (no compiled-in values).</summary>
public sealed record GenerationPolicy(
    string Version, string Label, IReadOnlyDictionary<string, RoomDimensionsDto> RoomDimensions,
    string EvidenceMode, double? SyntheticSetbackM, string? SyntheticRuleSetVersion, string? Jurisdiction = null);

public interface IGenerationPolicyProvider
{
    /// <summary>Null means unavailable (fail closed), never a permissive default.</summary>
    GenerationPolicy? Get();
}

public interface ILandRevisionStore
{
    Task<LandRevision?> GetCurrentAsync(Guid projectId, CancellationToken cancellationToken);
    Task<LandRevision?> GetAsync(Guid projectId, Guid landRevisionId, CancellationToken cancellationToken);

    /// <summary>Protected append: project row lock + owner + authorization version, then current-head CAS.</summary>
    Task<ProtectedWriteStatus> TryAppendAsync(LandRevision revision, Guid? expectedCurrentId, long authorizationVersion,
        CancellationToken cancellationToken);
}

public interface IGenerationJobStore
{
    bool SupportsDurableQueue => false;

    /// <summary>After a durable claim, recheck the original actor/session and applicable inputs before compute.</summary>
    Task<ProtectedWriteStatus> TryAuthorizeClaimedAsync(GenerationJob exact, long authorizationVersion, CancellationToken cancellationToken)
        => Task.FromResult(ProtectedWriteStatus.Written);
    Task<GenerationJob?> FindByKeyAsync(Guid projectId, Guid actorId, string idempotencyKey, CancellationToken cancellationToken);
    Task<GenerationJob?> GetAsync(Guid projectId, Guid jobId, CancellationToken cancellationToken);
    Task<IReadOnlyList<GenerationCandidate>> GetCandidatesAsync(Guid projectId, Guid jobId, CancellationToken cancellationToken);

    /// <summary>Protected insert of a Running/Queued job; a duplicate (project, actor, key) returns Conflict.</summary>
    Task<ProtectedWriteStatus> TryStartAsync(GenerationJob running, long authorizationVersion, CancellationToken cancellationToken);

    /// <summary>Atomic Queued -> Running claim for background execution.</summary>
    Task<ProtectedWriteStatus> TryMarkRunningAsync(Guid projectId, Guid jobId, Guid actorId, long authorizationVersion,
        CancellationToken cancellationToken) => Task.FromResult(ProtectedWriteStatus.Written);

    /// <summary>Protected Running/Queued -> terminal transition plus candidate inserts in one transaction.</summary>
    Task<ProtectedWriteStatus> TryCompleteAsync(GenerationJob completed, IReadOnlyList<GenerationCandidate> candidates,
        long authorizationVersion, CancellationToken cancellationToken);

    /// <summary>Atomically claims the oldest Queued job from persistent storage for durable multi-instance execution.</summary>
    Task<GenerationWorkItem?> ClaimNextQueuedAsync(string workerInstanceId, DateTimeOffset claimedAtUtc,
        CancellationToken cancellationToken) => Task.FromResult<GenerationWorkItem?>(null);

    /// <summary>Marks stale Running jobs whose lease expired as Failed without cancelling surviving Queued jobs.</summary>
    Task<int> RecoverStaleRunningJobsAsync(string reasonCode, DateTimeOffset staleBeforeUtc, DateTimeOffset completedAtUtc,
        CancellationToken cancellationToken) => MarkInterruptedJobsFailedAsync(reasonCode, completedAtUtc, cancellationToken);

    /// <summary>Internal worker-only terminal CAS: an exact nonterminal job may fail, never publish candidates.</summary>
    Task<bool> TryAbandonAsync(GenerationJob exact, DateTimeOffset completedAtUtc, CancellationToken cancellationToken)
        => Task.FromResult(false);

    /// <summary>Marks any jobs left Queued or Running from a prior process lifetime as Failed.</summary>
    Task<int> MarkInterruptedJobsFailedAsync(string reasonCode, DateTimeOffset completedAtUtc,
        CancellationToken cancellationToken) => Task.FromResult(0);
}

/// <summary>Private Python service (fail closed). Failures throw DependencyFailureException.</summary>
public interface IPlanningComputeClient
{
    Task<LandCheckResult> ValidateLandAsync(Guid projectId, Guid landRevisionId, MetricLandDto land, CancellationToken cancellationToken);

    /// <summary>Captain coordinate frame (CRS transformation, anchor, digest, physical edges). No persistence.</summary>
    Task<LandFrameResult> BuildLandFrameAsync(LandFrameInput input, CancellationToken cancellationToken);
    Task<FeasibilityResultDto> AssessFeasibilityAsync(GenerationInputDto input, bool syntheticReviewedSetbacks, CancellationToken cancellationToken);
    Task<FeasibilityResultDto> AssessFeasibilityAsync(GenerationInputDto input, bool syntheticReviewedSetbacks,
        ApplicableRegulatoryConstraintsDto? applicableConstraints, CancellationToken cancellationToken) =>
        AssessFeasibilityAsync(input, syntheticReviewedSetbacks, cancellationToken);
    Task<GenerationResultDto> RunGenerationAsync(GenerationInputDto input, bool syntheticReviewedSetbacks, CancellationToken cancellationToken);
    Task<GenerationResultDto> RunGenerationAsync(GenerationInputDto input, bool syntheticReviewedSetbacks,
        ApplicableRegulatoryConstraintsDto? applicableConstraints, CancellationToken cancellationToken) =>
        RunGenerationAsync(input, syntheticReviewedSetbacks, cancellationToken);
    /// <summary>
    /// V3 regulation-driven generation (<c>captain-generation-run/3</c>): site context, approved rules, design inputs.
    /// Default implementation refuses so existing fakes and clients keep compiling; the Python client implements it.
    /// </summary>
    Task<GenerationResultDto> RunGenerationV3Async(GenerationInputDto input, SiteContextV3Dto site,
        RegulationContextV3Dto regulation, DesignInputsV3Dto design, CancellationToken cancellationToken) =>
        throw new NotSupportedException("V3 generation is not available on this compute client.");
    /// <summary>V3 generation with the stored advanced requirements (<c>bm-requirements/3.0</c>, WP01).</summary>
    Task<GenerationResultDto> RunGenerationV3Async(GenerationInputDto input, SiteContextV3Dto site,
        RegulationContextV3Dto regulation, DesignInputsV3Dto design, System.Text.Json.JsonElement? requirements,
        CancellationToken cancellationToken) =>
        requirements is null
            ? RunGenerationV3Async(input, site, regulation, design, cancellationToken)
            : throw new NotSupportedException("V3 generation with requirements is not available on this compute client.");
    Task<PlanCheckResult> ValidatePlanAsync(PlanCheckRequest request, CancellationToken cancellationToken);
    Task<PlanComparisonResultDto> CompareAlternativesAsync(Guid projectId, Guid jobId, Guid landRevisionId,
        Guid requirementsRevisionId, IReadOnlyList<GenerationCandidate> candidates, CancellationToken cancellationToken) =>
        Task.FromResult(new PlanComparisonResultDto("captain-plan-comparison/1", jobId, projectId, landRevisionId, requirementsRevisionId, []));

    /// <summary>
    /// The limits of the buildable envelope that V3 generation will use for this input, so the area check cannot answer
    /// from different setbacks. Null when the envelope does not establish a setback for every side.
    /// </summary>
    Task<EnvelopeLimits?> EnvelopeLimitsAsync(GenerationInputDto input, V3GenerationContext context, CancellationToken cancellationToken) =>
        Task.FromResult<EnvelopeLimits?>(null);
}

/// <summary>One setback per boundary-ring edge, and the largest building footprint (setbacks and coverage together).</summary>
public sealed record EnvelopeLimits(IReadOnlyList<double> EdgeSetbacksM, double? MaxFootprintM2, double? MaxGrossFloorAreaM2 = null,
    int? MaxFloors = null);

/// <summary>Server-issued plan validation evidence (the only evidence a revision may cite).</summary>
public sealed record IssuedValidationEvidence(Guid ProjectId, Guid PlanId, PlanValidationReferenceDto Reference,
    IReadOnlyList<DiagnosticDto> Diagnostics);

public interface IPlanCreationStore
{
    /// <summary>
    /// Protected creation of a plan with its first immutable revision and the server-issued evidence it cites
    /// (project row lock + owner + version). An existing plan id returns Conflict.
    /// </summary>
    Task<ProtectedWriteStatus> TryCreateAsync(PlanRevisionSnapshot firstRevision, IssuedValidationEvidence evidence,
        long authorizationVersion, CancellationToken cancellationToken);
}

public sealed record PlanConfirmationSummary(Guid ConfirmationId, Guid ConfirmedRevisionId, string GeometryHash,
    Guid ValidationId, DateTimeOffset ConfirmedAtUtc, bool WarningAcknowledgement);

public sealed record PlanSummary(Guid PlanId, Guid? HeadRevisionId, long? HeadVersionNumber, DateTimeOffset? HeadCreatedAtUtc,
    PlanConfirmationSummary? Confirmation);

/// <summary>Read model of a project's plans (caller must establish ownership first).</summary>
public interface IPlanCatalog
{
    Task<IReadOnlyList<PlanSummary>> ListAsync(Guid projectId, CancellationToken cancellationToken);
}

public sealed record SurveyExtractionInput(Guid ExtractionId, Guid FileId, string MediaType, byte[] Content, string Sha256);

/// <summary>Validated, bounded extraction evidence. Outcome: COMPLETED / NEEDS_REVIEW / FAILED. Never an approval.</summary>
public sealed record SurveyExtractionOutput(string Outcome, string Method, string ExtractionJson);

/// <summary>Survey extraction on the private Python service (separate port so planning fakes stay unaffected).</summary>
public interface ISurveyExtractionClient
{
    Task<SurveyExtractionOutput> ExtractAsync(SurveyExtractionInput input, CancellationToken cancellationToken);
}

/// <summary>Stored extraction evidence for a survey (the caller must establish project ownership first).</summary>
public sealed record SurveyExtractionView(Guid ExtractionId, Guid SurveyId, string Outcome, string Method, string ExtractionJson,
    DateTimeOffset CreatedAtUtc);

public interface ISurveyExtractionReader
{
    Task<SurveyExtractionView?> GetAsync(Guid projectId, Guid surveyId, CancellationToken cancellationToken);
}

public interface IPlanVersionAppendStore
{
    /// <summary>
    /// Protected append of a new immutable revision citing server-issued evidence: project row lock + owner + version,
    /// head CAS from the expected base, ledger insert and head move in one transaction.
    /// </summary>
    Task<ProtectedWriteStatus> TryAppendWithEvidenceAsync(PlanRevisionSnapshot revision, IssuedValidationEvidence evidence,
        long authorizationVersion, CancellationToken cancellationToken);
}

public sealed record ReportSummary(Guid ReportId, string Status, Guid PlanId, Guid PlanRevisionId, Guid ConfirmationId,
    DateTimeOffset RequestedAtUtc, DateTimeOffset? CompletedAtUtc, string? FailureCode);

/// <summary>Owner-scoped report listing (the caller must establish ownership first). Bounded.</summary>
public interface IReportCatalog
{
    Task<IReadOnlyList<ReportSummary>> ListAsync(Guid projectId, int maximum, CancellationToken cancellationToken);
}

/// <summary>Durable survey extraction work (claims are atomic and leased; see the Infrastructure queue).</summary>
public interface ISurveyExtractionWork
{
    Task<IReadOnlyList<Guid>> FindClaimableAsync(int limit, CancellationToken cancellationToken);

    /// <summary>Claims and processes one survey; returns a short outcome label (never document content).</summary>
    Task<string> ProcessAsync(Guid surveyId, CancellationToken cancellationToken);

    /// <summary>Deletes survey blobs that no survey row references and that are older than the grace period.</summary>
    Task<string> ReconcileStorageAsync(CancellationToken cancellationToken);
}

public sealed record LifecycleMilestone(string Code, bool Satisfied, bool Required);

public sealed record LifecycleStaleness(int StaleGenerationJobs, int StalePlans, int SupersededConfirmations, int StaleReports);

public sealed record ProjectLifecycleView(Guid ProjectId, string Stage, IReadOnlyList<LifecycleMilestone> Milestones, LifecycleStaleness Stale,
    IReadOnlyList<string> NextActions);

/// <summary>Read-only lifecycle derivation (the caller must establish ownership first).</summary>
public interface IProjectLifecycleReader
{
    Task<ProjectLifecycleView> GetAsync(Guid projectId, CancellationToken cancellationToken);
}

/// <summary>Georeferenced source boundary (explicit CRS; never guessed). Captain-local frame contract captain-frame-v1.</summary>
public sealed record GeoreferenceInput(string SourceCrs, string? SourceUnit, string? CalculationCrs, IReadOnlyList<CoordinatePointDto> SourceExterior);

public sealed record LandFrameInput(string SourceCrs, string? SourceUnit, string? CalculationCrs, IReadOnlyList<CoordinatePointDto> Exterior,
    IReadOnlyList<LandEdge>? PreviousEdges, string? PreviousCrs = null, double[]? PreviousAnchor = null);

public sealed record LandEdge(Guid EdgeId, double[] Start, double[] End, double LengthM, double GridBearingDeg, string Role, Guid? ParentEdgeId);

public sealed record LandFrameResult(bool Valid, string Code, IReadOnlyList<CoordinatePointDto>? LocalExterior, string? FrameJson,
    string? GeometryDigest, IReadOnlyList<LandEdge>? Edges, string? Crs, double[]? Anchor);

/// <summary>
/// Canonical land geometry digest, byte-for-byte identical to python-services app/internal/land_frame.py:
/// open ring → counter-clockwise → start at the lexicographically smallest vertex (fixed 6-decimal text) →
/// SHA-256 over "captain-frame-v1|crs|anchorX,anchorY|x,y;x,y;...".
/// </summary>
public static class LandFrameDigest
{
    public const string FrameVersion = "captain-frame-v1";

    public static string Format(double value)
    {
        var text = Math.Round(value, 6, MidpointRounding.ToEven).ToString("F6", System.Globalization.CultureInfo.InvariantCulture);
        return text == "-0.000000" ? "0.000000" : text;
    }

    public static string Compute(string crs, double anchorX, double anchorY, IReadOnlyList<(double X, double Y)> localRing)
    {
        var ring = localRing.Select(p => (X: Math.Round(p.X, 6), Y: Math.Round(p.Y, 6))).ToList();
        if (ring.Count > 1 && ring[0] == ring[^1]) ring.RemoveAt(ring.Count - 1);
        var area2 = 0.0;
        for (var i = 0; i < ring.Count; i++)
        {
            var (x1, y1) = ring[i];
            var (x2, y2) = ring[(i + 1) % ring.Count];
            area2 += x1 * y2 - x2 * y1;
        }
        if (area2 < 0) ring.Reverse();
        var start = Enumerable.Range(0, ring.Count)
            .OrderBy(i => Format(ring[i].X), StringComparer.Ordinal).ThenBy(i => Format(ring[i].Y), StringComparer.Ordinal).First();
        var ordered = ring.Skip(start).Concat(ring.Take(start));
        var payload = $"{FrameVersion}|{crs}|{Format(anchorX)},{Format(anchorY)}|" + string.Join(';', ordered.Select(p => $"{Format(p.X)},{Format(p.Y)}"));
        return Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.ASCII.GetBytes(payload)));
    }
}

/// <summary>The blocking findings behind the edit preview refused in this request, for the customer message.</summary>
public interface IEditRejectionReasons
{
    IReadOnlyList<DiagnosticDto> Blocking { get; }
}
