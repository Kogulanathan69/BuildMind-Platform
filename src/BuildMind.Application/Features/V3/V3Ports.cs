using System.Text.Json;

namespace BuildMind.Application.Features.V3;

/// <summary>Owner-scoped, append-only store of authoritative plan revisions (optimistic concurrency on the revision).</summary>
public interface IV3PlanRevisionStore
{
    /// <summary>Latest revision of a plan the owner owns; <c>null</c> when absent or not owned.</summary>
    Task<V3PlanRevision?> GetLatestAsync(Guid ownerId, Guid projectId, Guid planId, CancellationToken cancellationToken);

    Task<V3PlanRevision?> GetAsync(Guid ownerId, Guid projectId, Guid planId, int revision, CancellationToken cancellationToken);

    Task<IReadOnlyList<V3PlanRevision>> ListAsync(Guid ownerId, Guid projectId, Guid planId, CancellationToken cancellationToken);

    /// <summary>Appends <paramref name="next"/> only if the latest stored revision is still <paramref name="expectedRevision"/>.
    /// Returns false on a concurrency conflict (nothing written).</summary>
    Task<bool> TryAppendAsync(V3PlanRevision next, int expectedRevision, CancellationToken cancellationToken);
}

/// <summary>Python V3 services: edit, refine, render, requirements check. Throws <see cref="V3DependencyException"/> when
/// the service is unavailable or answers malformed data; callers never substitute a fake result.</summary>
public interface IV3ComputePort
{
    Task<V3EditComputeResult> EditAsync(string geometryJson, string baseIntegrityHash, IReadOnlyList<JsonElement> operations,
        JsonElement? requirements, IReadOnlyDictionary<string, string>? slotOfSpace, CancellationToken cancellationToken);

    Task<JsonElement> RefineAsync(string geometryJson, string baseIntegrityHash, string request, JsonElement? requirements,
        IReadOnlyDictionary<string, string>? slotOfSpace, CancellationToken cancellationToken);

    Task<RenderResult> RenderAsync(string geometryJson, string projectName, DateOnly drawingDate, IReadOnlyList<string> kinds,
        JsonElement? evidence, JsonElement? regulationContext, CancellationToken cancellationToken);

    /// <summary>captain-regulation-validation/3 per-rule report for one exact geometry revision.</summary>
    Task<JsonElement> ValidateRegulationAsync(string geometryJson, JsonElement regulationContext, CancellationToken cancellationToken);

    Task<JsonElement> CheckRequirementsAsync(JsonElement requirements, JsonElement rooms, int floorCount,
        CancellationToken cancellationToken);
}

public sealed class V3DependencyException(string code) : Exception(code)
{
    public string Code { get; } = code;
}

public interface IV3RefinementProposalStore
{
    Task AddAsync(IReadOnlyList<V3RefinementProposal> proposals, CancellationToken cancellationToken);
    Task<V3RefinementProposal?> GetAsync(Guid ownerId, Guid projectId, Guid planId, string proposalId, CancellationToken cancellationToken);
    Task<bool> TrySetStateAsync(V3RefinementProposal proposal, string fromState, string toState, CancellationToken cancellationToken);
}

public interface IArtifactJobStore
{
    Task<IReadOnlyList<ArtifactJob>> ListCompletedAsync(Guid ownerId, Guid projectId, CancellationToken cancellationToken);
    Task<ArtifactJob?> FindByIdempotencyKeyAsync(Guid ownerId, string idempotencyKey, CancellationToken cancellationToken);
    Task<ArtifactJob?> GetAsync(Guid ownerId, Guid jobId, CancellationToken cancellationToken);
    Task<bool> TryAddAsync(ArtifactJob job, CancellationToken cancellationToken);

    /// <summary>Atomically claims the oldest due job (QUEUED, or RETRY_WAIT whose time has come) and marks it RUNNING.</summary>
    Task<ArtifactJob?> ClaimNextAsync(DateTime nowUtc, CancellationToken cancellationToken);

    /// <summary>Writes <paramref name="updated"/> only if the stored version is still <paramref name="expectedVersion"/>.</summary>
    Task<bool> TryUpdateAsync(ArtifactJob updated, long expectedVersion, CancellationToken cancellationToken);
}

public interface IArtifactRecordStore
{
    Task AddAsync(ArtifactRecord record, CancellationToken cancellationToken);
    Task<ArtifactRecord?> GetOwnedAsync(Guid ownerId, Guid artifactId, CancellationToken cancellationToken);
    Task<IReadOnlyList<ArtifactRecord>> ListForJobAsync(Guid ownerId, Guid jobId, CancellationToken cancellationToken);
    Task<long> TotalBytesAsync(Guid ownerId, CancellationToken cancellationToken);
    Task<IReadOnlyList<ArtifactRecord>> ListExpiredAsync(DateTime nowUtc, int max, CancellationToken cancellationToken);
    Task RemoveAsync(Guid artifactId, CancellationToken cancellationToken);
}

/// <summary>Opaque blob storage keyed by artifact id. Implementations never derive locations from user input and never
/// return a location to callers.</summary>
public interface IArtifactBlobStore
{
    Task PutAsync(Guid artifactId, byte[] content, CancellationToken cancellationToken);
    Task<byte[]?> GetAsync(Guid artifactId, CancellationToken cancellationToken);
    Task DeleteAsync(Guid artifactId, CancellationToken cancellationToken);
}

public interface IRequirementsV3Store
{
    Task<RequirementsV3Revision?> GetLatestAsync(Guid ownerId, Guid projectId, CancellationToken cancellationToken);
    Task<IReadOnlyList<RequirementsV3Revision>> ListAsync(Guid ownerId, Guid projectId, CancellationToken cancellationToken);
    Task<bool> TryAppendAsync(RequirementsV3Revision next, int expectedRevision, CancellationToken cancellationToken);
}

/// <summary>Owner check for a project (the project exists and belongs to the user).</summary>
public interface IV3ProjectOwnership
{
    Task<bool> OwnsAsync(Guid ownerId, Guid projectId, CancellationToken cancellationToken);
}

/// <summary>
/// Stores revision 1 (<c>bm-geometry/3.x</c>) of every accepted plan of a completed V3 generation job. The geometry is
/// the authoritative document produced by the V3 engine in the same run (never rebuilt from the V2 draft).
/// </summary>
public interface IV3GenerationResultSink
{
    Task StoreAsync(Guid ownerId, Guid projectId, Guid jobId, IReadOnlyList<Guid> planIds, CancellationToken cancellationToken);
}
