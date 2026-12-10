using BuildMind.Application.Features.Generation.Contracts;

namespace BuildMind.Application.Features.Generation.Abstractions;

/// <summary>Typed private generation engine port backed by Python FastAPI.</summary>
public interface IGenerationEngineClient
{
    Task<GenerationResultDto> GenerateAsync(GenerationInputDto input, CancellationToken cancellationToken);
}

public sealed record GenerationAuthorizationSnapshot(
    Guid ProjectId,
    Guid ActorId,
    long AuthorizationVersion);

public enum GenerationAuthorizationStatus
{
    Authorized,
    Denied
}

public sealed record GenerationAuthorizationResult(
    GenerationAuthorizationStatus Status,
    GenerationAuthorizationSnapshot? Snapshot = null);

/// <summary>Authoritative M1 owner-scoped project authorization port for M6 generation.</summary>
public interface IGenerationAuthorizationPort
{
    Task<GenerationAuthorizationResult> AuthorizeOwnerAsync(
        Guid projectId,
        Guid authenticatedActorId,
        CancellationToken cancellationToken);
}

public enum GenerationInputResolutionStatus
{
    Ready,
    StaleRevision,
    Incomplete,
    Unavailable,
    Unauthorized
}

public sealed record GenerationInputResolution(
    GenerationInputResolutionStatus Status,
    GenerationInputDto? Input = null,
    IReadOnlyList<string>? DiagnosticCodes = null);

/// <summary>
/// Resolves confirmed M2 land, M5 readiness/requirements snapshot, and reviewed regulatory evidence
/// bound to exact project/land/requirements revisions.
/// </summary>
public interface IGenerationInputContextPort
{
    Task<GenerationInputResolution> ResolveAsync(
        GenerationAuthorizationSnapshot authorization,
        Guid? expectedLandRevisionId,
        Guid? expectedRequirementsRevisionId,
        int seed,
        CancellationToken cancellationToken);

    Task<bool> AreRevisionsCurrentAsync(
        GenerationAuthorizationSnapshot authorization,
        Guid landRevisionId,
        Guid requirementsRevisionId,
        CancellationToken cancellationToken);
}

/// <summary>
/// M3/M7 authoritative evidence gate for each generated D05 draft alternative.
/// Implementations MUST resolve independently trusted, immutable candidate geometry,
/// reviewed regulatory provenance, validation binding, and current revision context;
/// never treat the Python-generated ValidationResultDto flags as proof.
/// This check is a preflight gate, NOT a substitute for M4's atomic terminal transaction
/// revalidation of the same evidence. No production implementation is registered yet.
/// </summary>
public interface IGenerationAlternativeEvidenceVerifier
{
    Task<bool> VerifyAsync(
        GenerationAuthorizationSnapshot authorization,
        GenerationInputDto input,
        GenerationAlternativeDto alternative,
        CancellationToken cancellationToken);
}

public enum GenerationJobCreateStatus
{
    Created,
    Replayed,
    IdempotencyConflict,
    AuthorizationDenied,
    AuthorizationVersionMismatch
}

public sealed record GenerationJobCreateResult(
    GenerationJobCreateStatus Status,
    GenerationJobDto? Job = null);

public enum GenerationJobTransitionStatus
{
    Transitioned,
    Conflict,
    NotFound,
    AuthorizationVersionMismatch
}

public sealed record GenerationJobTransitionResult(
    GenerationJobTransitionStatus Status,
    GenerationJobDto? Job = null);

/// <summary>
/// M4 durable persistence port for generation jobs and validated alternatives.
/// Every operation receives a trusted actor/project/version snapshot obtained from M1.
/// M4 MUST verify the actor still owns the project AND the authorization version still
/// matches while holding the canonical project-row lock in the SAME MySQL transaction
/// as each insert, CAS update, or owner-scoped read. The M1 read alone is not a lock.
/// For a SUCCEEDED transition, M4 must additionally atomically revalidate current
/// land/requirements heads, reviewed evidence and candidate freshness, and insert
/// every returned alternative or NONE; a preflight M6 recheck is not sufficient.
/// The interface is intentionally not registered until M4 supplies these guarantees.
/// </summary>
public interface IGenerationJobRepository
{
    Task<GenerationJobCreateResult> TryCreateQueuedAsync(
        GenerationJobDto queuedJob,
        GenerationAuthorizationSnapshot authorization,
        CancellationToken cancellationToken);

    Task<GenerationJobTransitionResult> TryTransitionAsync(
        GenerationJobDto previous,
        GenerationJobDto proposed,
        GenerationAuthorizationSnapshot authorization,
        CancellationToken cancellationToken);

    /// <summary>
    /// Return null for absent or unauthorized/revoked/stale-version rows; never return
    /// a job unless its project owner and authorization version are current.
    /// </summary>
    Task<GenerationJobDto?> GetByIdAsync(
        GenerationAuthorizationSnapshot authorization,
        Guid jobId,
        CancellationToken cancellationToken);
}
