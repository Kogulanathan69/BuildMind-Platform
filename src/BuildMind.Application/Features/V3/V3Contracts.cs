using System.Text.Json;

namespace BuildMind.Application.Features.V3;

/// <summary>Outcome of a V3 application operation. Not-owned resources are reported as <see cref="V3Status.NotFound"/>.</summary>
public enum V3Status
{
    Ok,
    NotFound,
    Invalid,
    Conflict,
    Rejected,
    Unavailable,
}

public sealed record V3Outcome<T>(V3Status Status, T? Value, string? Code = null, string? Detail = null)
{
    public static V3Outcome<T> Ok(T value) => new(V3Status.Ok, value);
    public static V3Outcome<T> Fail(V3Status status, string code, string? detail = null) => new(status, default, code, detail);
}

/// <summary>One immutable, authoritative <c>bm-geometry/3.x</c> plan revision.</summary>
public sealed record V3PlanRevision(
    Guid Id,
    Guid OwnerId,
    Guid ProjectId,
    Guid PlanId,
    int Revision,
    string IntegrityHash,
    string? ParentIntegrityHash,
    string GeometryJson,
    string Source, // GENERATED | EDITED | REFINED
    string? ChangeSummary,
    DateTime CreatedAtUtc)
{
    /// <summary>
    /// The land + V3 regulation context the plan was generated against ({land, regulation, parkingSpaces}); carried to
    /// every later revision so per-rule evidence is recomputed for each exact revision. Null when not captured.
    /// </summary>
    public string? RegulationContextJson { get; init; }
}

public sealed record V3PlanEditResult(
    string Status, // ACCEPTED | REJECTED
    V3PlanRevision? Revision,
    IReadOnlyList<V3Finding> Rejections,
    IReadOnlyList<V3Finding> Warnings,
    IReadOnlyList<string> Changes,
    JsonElement? Diff);

public sealed record V3Finding(string Code, string? Detail, string? Ref);

/// <summary>What the Python edit service returned (captain-plan-edit-result/3).</summary>
public sealed record V3EditComputeResult(
    string Status,
    IReadOnlyList<V3Finding> Rejections,
    IReadOnlyList<V3Finding> Warnings,
    IReadOnlyList<string> Changes,
    string? GeometryJson,
    string? IntegrityHash,
    string? ParentIntegrityHash,
    int? Revision,
    JsonElement? Diff);

/// <summary>A stored refinement proposal (captain-plan-refine-result/3 item) awaiting the customer's decision.</summary>
public sealed record V3RefinementProposal(
    string ProposalId,
    Guid OwnerId,
    Guid ProjectId,
    Guid PlanId,
    int BaseRevision,
    string BaseIntegrityHash,
    string Kind, // GEOMETRY_EDIT | REQUIREMENTS_CHANGE
    string Title,
    string RequestText,
    string Interpreter,
    string? OperationsJson,
    string? ResultIntegrityHash,
    string? RequirementsPatchJson,
    string State, // PROPOSED | ACCEPTED | REJECTED | SUPERSEDED
    DateTime CreatedAtUtc);

public sealed record V3RefinementResult(
    string Status, // PROPOSED | INFEASIBLE | UNSUPPORTED
    string Interpreter,
    bool LanguageModelUsed,
    JsonElement Raw);

public static class ArtifactKinds
{
    public const string PdfA3 = "PDF_A3";
    public const string PdfA1 = "PDF_A1";
    public const string Dxf = "DXF";
    public const string Svg = "SVG";
    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal) { PdfA3, PdfA1, Dxf, Svg };
}

public static class ArtifactJobStates
{
    public const string Queued = "QUEUED";
    public const string Running = "RUNNING";
    public const string RetryWait = "RETRY_WAIT";
    public const string Succeeded = "SUCCEEDED";
    public const string Failed = "FAILED";
    public const string Cancelled = "CANCELLED";
}

public sealed record ArtifactJob(
    Guid Id,
    Guid OwnerId,
    Guid ProjectId,
    Guid PlanId,
    int Revision,
    string GeometryHash,
    IReadOnlyList<string> Kinds,
    string IdempotencyKey,
    string State,
    int Attempts,
    bool CancelRequested,
    int ArtifactsDone,
    string? FailureCode,
    DateTime CreatedAtUtc,
    DateTime? NextAttemptAtUtc,
    DateTime? CompletedAtUtc,
    long Version);

/// <summary>Metadata of a stored artifact. The storage location is never part of the contract.</summary>
public sealed record ArtifactRecord(
    Guid Id,
    Guid OwnerId,
    Guid ProjectId,
    Guid PlanId,
    int Revision,
    string GeometryHash,
    Guid JobId,
    string Kind,
    string FileName,
    string MediaType,
    long SizeBytes,
    string Sha256,
    string DrawingsVersion,
    DateTime CreatedAtUtc,
    DateTime ExpiresAtUtc);

/// <summary>One rendered file from the Python drawing service (captain-drawings-result/3).</summary>
public sealed record RenderedArtifact(string Kind, string FileName, string MediaType, long SizeBytes, string Sha256, byte[] Content);

public sealed record RenderResult(string DrawingsVersion, string GeometryHash, int Revision, IReadOnlyList<RenderedArtifact> Artifacts);

public sealed record ArtifactDownload(ArtifactRecord Record, byte[] Content);

/// <summary>Stored <c>bm-requirements/3.0</c> revision (immutable; the latest one drives V3 generation).</summary>
public sealed record RequirementsV3Revision(
    Guid Id, Guid OwnerId, Guid ProjectId, int Revision, string PayloadJson, string PayloadSha256, bool Valid,
    string ConflictsJson, DateTime CreatedAtUtc);

public sealed class ArtifactOptions
{
    public const string Section = "BuildMind:V3:Artifacts";
    public int MaxAttempts { get; init; } = 3;
    public int RetryDelaySeconds { get; init; } = 30;
    public long MaxBytesPerOwner { get; init; } = 500L * 1024 * 1024;
    public long MaxBytesPerFile { get; init; } = 25L * 1024 * 1024;
    public int RetentionDays { get; init; } = 90;
}
