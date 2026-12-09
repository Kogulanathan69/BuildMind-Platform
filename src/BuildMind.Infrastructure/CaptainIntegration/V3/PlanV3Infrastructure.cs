using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using BuildMind.Application.Abstractions.Errors;
using BuildMind.Application.Features.Generation.Contracts;
using BuildMind.Application.Features.V3;
using BuildMind.Infrastructure.Integration;
using BuildMind.Infrastructure.Persistence;
using BuildMind.Infrastructure.Persistence.Records;
using BuildMind.Infrastructure.Persistence.Records.Planning;
using BuildMind.Infrastructure.Persistence.Records.PlanV3;
using Microsoft.EntityFrameworkCore;

namespace BuildMind.Infrastructure.CaptainIntegration.V3;

// WP11-WP13 infrastructure for the V3 application services (BuildMind.Application.Features.V3).
// STATUS: IMPLEMENTED_UNVERIFIED — not compiled in the session environment (NuGet blocked); see
// docs/v3/21-uncompiled-dotnet-register.md. The application logic it serves is compiled and exercised by
// tests/BuildMind.V3.OfflineChecks.

internal sealed class EfV3PlanRevisionStore(BuildMindDbContext db) : IV3PlanRevisionStore
{
    public async Task<V3PlanRevision?> GetLatestAsync(Guid ownerId, Guid projectId, Guid planId, CancellationToken ct) =>
        Map(await db.Set<PlanRevisionV3Record>().AsNoTracking()
            .Where(r => r.OwnerId == ownerId && r.ProjectId == projectId && r.PlanId == planId)
            .OrderByDescending(r => r.Revision).FirstOrDefaultAsync(ct).ConfigureAwait(false));

    public async Task<V3PlanRevision?> GetAsync(Guid ownerId, Guid projectId, Guid planId, int revision, CancellationToken ct) =>
        Map(await db.Set<PlanRevisionV3Record>().AsNoTracking()
            .FirstOrDefaultAsync(r => r.OwnerId == ownerId && r.ProjectId == projectId && r.PlanId == planId && r.Revision == revision, ct)
            .ConfigureAwait(false));

    public async Task<IReadOnlyList<V3PlanRevision>> ListAsync(Guid ownerId, Guid projectId, Guid planId, CancellationToken ct) =>
        (await db.Set<PlanRevisionV3Record>().AsNoTracking()
            .Where(r => r.OwnerId == ownerId && r.ProjectId == projectId && r.PlanId == planId)
            .OrderBy(r => r.Revision).ToListAsync(ct).ConfigureAwait(false)).Select(r => Map(r)!).ToList();

    public async Task<bool> TryAppendAsync(V3PlanRevision next, int expectedRevision, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false);
        var latest = await db.Set<PlanRevisionV3Record>().Where(r => r.PlanId == next.PlanId)
            .MaxAsync(r => (int?)r.Revision, ct).ConfigureAwait(false) ?? 0;
        if (latest != expectedRevision || next.Revision != expectedRevision + 1)
            return false;
        db.Add(new PlanRevisionV3Record
        {
            Id = next.Id, OwnerId = next.OwnerId, ProjectId = next.ProjectId, PlanId = next.PlanId, Revision = next.Revision,
            IntegrityHash = next.IntegrityHash, ParentIntegrityHash = next.ParentIntegrityHash, GeometryJson = next.GeometryJson,
            Source = next.Source, ChangeSummary = next.ChangeSummary, CreatedAtUtc = next.CreatedAtUtc,
            RegulationContextJson = next.RegulationContextJson,
        });
        try
        {
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            await tx.CommitAsync(ct).ConfigureAwait(false);
            return true;
        }
        catch (DbUpdateException)
        {
            // unique (plan_id, revision): another writer won the race; nothing of ours is committed
            db.ChangeTracker.Clear();
            return false;
        }
    }

    private static V3PlanRevision? Map(PlanRevisionV3Record? r) => r is null ? null :
        new V3PlanRevision(r.Id, r.OwnerId, r.ProjectId, r.PlanId, r.Revision, r.IntegrityHash, r.ParentIntegrityHash, r.GeometryJson,
            r.Source, r.ChangeSummary, r.CreatedAtUtc) { RegulationContextJson = r.RegulationContextJson };
}

internal sealed class EfRefinementProposalStore(BuildMindDbContext db) : IV3RefinementProposalStore
{
    public async Task AddAsync(IReadOnlyList<V3RefinementProposal> proposals, CancellationToken ct)
    {
        foreach (var p in proposals)
        {
            var exists = await db.Set<RefinementProposalV3Record>()
                .AnyAsync(r => r.OwnerId == p.OwnerId && r.PlanId == p.PlanId && r.ProposalId == p.ProposalId, ct).ConfigureAwait(false);
            if (exists)
                continue; // proposal ids are content hashes: the same proposal is stored once
            db.Add(new RefinementProposalV3Record
            {
                Id = Guid.NewGuid(), ProposalId = p.ProposalId, OwnerId = p.OwnerId, ProjectId = p.ProjectId, PlanId = p.PlanId,
                BaseRevision = p.BaseRevision, BaseIntegrityHash = p.BaseIntegrityHash, Kind = p.Kind, Title = p.Title,
                RequestText = p.RequestText, Interpreter = p.Interpreter, OperationsJson = p.OperationsJson,
                ResultIntegrityHash = p.ResultIntegrityHash, RequirementsPatchJson = p.RequirementsPatchJson, State = p.State,
                CreatedAtUtc = p.CreatedAtUtc, RowVersion = 1,
            });
        }
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    public async Task<V3RefinementProposal?> GetAsync(Guid ownerId, Guid projectId, Guid planId, string proposalId, CancellationToken ct)
    {
        var r = await db.Set<RefinementProposalV3Record>().AsNoTracking()
            .FirstOrDefaultAsync(x => x.OwnerId == ownerId && x.ProjectId == projectId && x.PlanId == planId && x.ProposalId == proposalId, ct)
            .ConfigureAwait(false);
        return r is null ? null : new V3RefinementProposal(r.ProposalId, r.OwnerId, r.ProjectId, r.PlanId, r.BaseRevision,
            r.BaseIntegrityHash, r.Kind, r.Title, r.RequestText, r.Interpreter, r.OperationsJson, r.ResultIntegrityHash,
            r.RequirementsPatchJson, r.State, r.CreatedAtUtc);
    }

    public async Task<bool> TrySetStateAsync(V3RefinementProposal proposal, string fromState, string toState, CancellationToken ct)
    {
        var rows = await db.Set<RefinementProposalV3Record>()
            .Where(x => x.OwnerId == proposal.OwnerId && x.PlanId == proposal.PlanId && x.ProposalId == proposal.ProposalId && x.State == fromState)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.State, toState).SetProperty(x => x.RowVersion, x => x.RowVersion + 1), ct)
            .ConfigureAwait(false);
        return rows == 1;
    }
}

internal sealed class EfArtifactJobStore(BuildMindDbContext db) : IArtifactJobStore
{
    public async Task<IReadOnlyList<ArtifactJob>> ListCompletedAsync(Guid ownerId, Guid projectId, CancellationToken ct) =>
        (await db.Set<ArtifactJobV3Record>().AsNoTracking()
            .Where(r => r.OwnerId == ownerId && r.ProjectId == projectId && r.State == ArtifactJobStates.Succeeded)
            .OrderByDescending(r => r.CompletedAtUtc).ThenByDescending(r => r.Id)
            .Take(20).ToListAsync(ct).ConfigureAwait(false)).Select(r => Map(r)!).ToArray();

    public async Task<ArtifactJob?> FindByIdempotencyKeyAsync(Guid ownerId, string key, CancellationToken ct) =>
        Map(await db.Set<ArtifactJobV3Record>().AsNoTracking().FirstOrDefaultAsync(r => r.OwnerId == ownerId && r.IdempotencyKey == key, ct)
            .ConfigureAwait(false));

    public async Task<ArtifactJob?> GetAsync(Guid ownerId, Guid jobId, CancellationToken ct) =>
        Map(await db.Set<ArtifactJobV3Record>().AsNoTracking().FirstOrDefaultAsync(r => r.OwnerId == ownerId && r.Id == jobId, ct)
            .ConfigureAwait(false));

    public async Task<bool> TryAddAsync(ArtifactJob job, CancellationToken ct)
    {
        db.Add(ToRecord(job));
        try
        {
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            return true;
        }
        catch (DbUpdateException)
        {
            db.ChangeTracker.Clear();
            return false; // unique (owner, idempotency_key)
        }
    }

    public async Task<ArtifactJob?> ClaimNextAsync(DateTime nowUtc, CancellationToken ct)
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var candidate = await db.Set<ArtifactJobV3Record>().AsNoTracking()
                .Where(r => r.State == ArtifactJobStates.Queued || (r.State == ArtifactJobStates.RetryWait && r.NextAttemptAtUtc <= nowUtc))
                .OrderBy(r => r.CreatedAtUtc).FirstOrDefaultAsync(ct).ConfigureAwait(false);
            if (candidate is null)
                return null;
            var claimed = await db.Set<ArtifactJobV3Record>()
                .Where(r => r.Id == candidate.Id && r.Version == candidate.Version)
                .ExecuteUpdateAsync(s => s.SetProperty(r => r.State, ArtifactJobStates.Running)
                    .SetProperty(r => r.Attempts, r => r.Attempts + 1)
                    .SetProperty(r => r.Version, r => r.Version + 1), ct).ConfigureAwait(false);
            if (claimed == 1)
                return Map(await db.Set<ArtifactJobV3Record>().AsNoTracking().FirstAsync(r => r.Id == candidate.Id, ct).ConfigureAwait(false));
        }
        return null;
    }

    public async Task<bool> TryUpdateAsync(ArtifactJob u, long expectedVersion, CancellationToken ct) =>
        await db.Set<ArtifactJobV3Record>().Where(r => r.Id == u.Id && r.Version == expectedVersion)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.State, u.State).SetProperty(r => r.Attempts, u.Attempts)
                .SetProperty(r => r.CancelRequested, u.CancelRequested).SetProperty(r => r.ArtifactsDone, u.ArtifactsDone)
                .SetProperty(r => r.FailureCode, u.FailureCode).SetProperty(r => r.NextAttemptAtUtc, u.NextAttemptAtUtc)
                .SetProperty(r => r.CompletedAtUtc, u.CompletedAtUtc).SetProperty(r => r.Version, u.Version), ct)
            .ConfigureAwait(false) == 1;

    private static ArtifactJobV3Record ToRecord(ArtifactJob j) => new()
    {
        Id = j.Id, OwnerId = j.OwnerId, ProjectId = j.ProjectId, PlanId = j.PlanId, Revision = j.Revision, GeometryHash = j.GeometryHash,
        KindsCsv = string.Join(',', j.Kinds), IdempotencyKey = j.IdempotencyKey, State = j.State, Attempts = j.Attempts,
        CancelRequested = j.CancelRequested, ArtifactsDone = j.ArtifactsDone, FailureCode = j.FailureCode, CreatedAtUtc = j.CreatedAtUtc,
        NextAttemptAtUtc = j.NextAttemptAtUtc, CompletedAtUtc = j.CompletedAtUtc, Version = j.Version,
    };

    private static ArtifactJob? Map(ArtifactJobV3Record? r) => r is null ? null :
        new ArtifactJob(r.Id, r.OwnerId, r.ProjectId, r.PlanId, r.Revision, r.GeometryHash, r.KindsCsv.Split(','), r.IdempotencyKey,
            r.State, r.Attempts, r.CancelRequested, r.ArtifactsDone, r.FailureCode, r.CreatedAtUtc, r.NextAttemptAtUtc, r.CompletedAtUtc, r.Version);
}

internal sealed class EfArtifactRecordStore(BuildMindDbContext db) : IArtifactRecordStore
{
    public async Task AddAsync(ArtifactRecord a, CancellationToken ct)
    {
        db.Add(new ArtifactV3Record
        {
            Id = a.Id, OwnerId = a.OwnerId, ProjectId = a.ProjectId, PlanId = a.PlanId, Revision = a.Revision, GeometryHash = a.GeometryHash,
            JobId = a.JobId, Kind = a.Kind, FileName = a.FileName, MediaType = a.MediaType, SizeBytes = a.SizeBytes, Sha256 = a.Sha256,
            DrawingsVersion = a.DrawingsVersion, CreatedAtUtc = a.CreatedAtUtc, ExpiresAtUtc = a.ExpiresAtUtc,
        });
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    public async Task<ArtifactRecord?> GetOwnedAsync(Guid ownerId, Guid artifactId, CancellationToken ct) =>
        Map(await db.Set<ArtifactV3Record>().AsNoTracking().FirstOrDefaultAsync(r => r.OwnerId == ownerId && r.Id == artifactId, ct)
            .ConfigureAwait(false));

    public async Task<IReadOnlyList<ArtifactRecord>> ListForJobAsync(Guid ownerId, Guid jobId, CancellationToken ct) =>
        (await db.Set<ArtifactV3Record>().AsNoTracking().Where(r => r.OwnerId == ownerId && r.JobId == jobId).OrderBy(r => r.Kind)
            .ToListAsync(ct).ConfigureAwait(false)).Select(r => Map(r)!).ToList();

    public async Task<long> TotalBytesAsync(Guid ownerId, CancellationToken ct) =>
        await db.Set<ArtifactV3Record>().Where(r => r.OwnerId == ownerId).SumAsync(r => (long?)r.SizeBytes, ct).ConfigureAwait(false) ?? 0;

    public async Task<IReadOnlyList<ArtifactRecord>> ListExpiredAsync(DateTime nowUtc, int max, CancellationToken ct) =>
        (await db.Set<ArtifactV3Record>().AsNoTracking().Where(r => r.ExpiresAtUtc <= nowUtc).OrderBy(r => r.ExpiresAtUtc).Take(max)
            .ToListAsync(ct).ConfigureAwait(false)).Select(r => Map(r)!).ToList();

    public async Task RemoveAsync(Guid artifactId, CancellationToken ct) =>
        await db.Set<ArtifactV3Record>().Where(r => r.Id == artifactId).ExecuteDeleteAsync(ct).ConfigureAwait(false);

    private static ArtifactRecord? Map(ArtifactV3Record? r) => r is null ? null :
        new ArtifactRecord(r.Id, r.OwnerId, r.ProjectId, r.PlanId, r.Revision, r.GeometryHash, r.JobId, r.Kind, r.FileName, r.MediaType,
            r.SizeBytes, r.Sha256, r.DrawingsVersion, r.CreatedAtUtc, r.ExpiresAtUtc);
}

internal sealed class EfRequirementsV3Store(BuildMindDbContext db) : IRequirementsV3Store
{
    public async Task<RequirementsV3Revision?> GetLatestAsync(Guid ownerId, Guid projectId, CancellationToken ct) =>
        Map(await db.Set<RequirementsRevisionV3Record>().AsNoTracking().Where(r => r.OwnerId == ownerId && r.ProjectId == projectId)
            .OrderByDescending(r => r.Revision).FirstOrDefaultAsync(ct).ConfigureAwait(false));

    public async Task<IReadOnlyList<RequirementsV3Revision>> ListAsync(Guid ownerId, Guid projectId, CancellationToken ct) =>
        (await db.Set<RequirementsRevisionV3Record>().AsNoTracking().Where(r => r.OwnerId == ownerId && r.ProjectId == projectId)
            .OrderBy(r => r.Revision).ToListAsync(ct).ConfigureAwait(false)).Select(r => Map(r)!).ToList();

    public async Task<bool> TryAppendAsync(RequirementsV3Revision next, int expectedRevision, CancellationToken ct)
    {
        db.Add(new RequirementsRevisionV3Record
        {
            Id = next.Id, OwnerId = next.OwnerId, ProjectId = next.ProjectId, Revision = next.Revision, PayloadJson = next.PayloadJson,
            PayloadSha256 = next.PayloadSha256, Valid = next.Valid, ConflictsJson = next.ConflictsJson, CreatedAtUtc = next.CreatedAtUtc,
        });
        try
        {
            var latest = await db.Set<RequirementsRevisionV3Record>().Where(r => r.ProjectId == next.ProjectId)
                .MaxAsync(r => (int?)r.Revision, ct).ConfigureAwait(false) ?? 0;
            if (latest != expectedRevision)
            {
                db.ChangeTracker.Clear();
                return false;
            }
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            return true;
        }
        catch (DbUpdateException)
        {
            db.ChangeTracker.Clear();
            return false; // unique (project, revision)
        }
    }

    private static RequirementsV3Revision? Map(RequirementsRevisionV3Record? r) => r is null ? null :
        new RequirementsV3Revision(r.Id, r.OwnerId, r.ProjectId, r.Revision, r.PayloadJson, r.PayloadSha256, r.Valid, r.ConflictsJson, r.CreatedAtUtc);
}

internal sealed class EfV3ProjectOwnership(BuildMindDbContext db) : IV3ProjectOwnership
{
    public Task<bool> OwnsAsync(Guid ownerId, Guid projectId, CancellationToken ct) =>
        db.Set<ProjectRecord>().AnyAsync(p => p.Id == projectId && p.OwnerId == ownerId, ct);
}

/// <summary>Artifact bytes on the local filesystem under a configured root. The file name is the artifact GUID only;
/// no user-supplied text reaches a path and paths are never returned to callers.</summary>
internal sealed class FileSystemArtifactBlobStore(string root) : IArtifactBlobStore
{
    private string PathOf(Guid id) => System.IO.Path.Combine(root, id.ToString("N")[..2], id.ToString("N") + ".bin");

    public async Task PutAsync(Guid artifactId, byte[] content, CancellationToken ct)
    {
        var path = PathOf(artifactId);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp-" + Guid.NewGuid().ToString("N");
        await File.WriteAllBytesAsync(tmp, content, ct).ConfigureAwait(false);
        File.Move(tmp, path, overwrite: false);
    }

    public async Task<byte[]?> GetAsync(Guid artifactId, CancellationToken ct)
    {
        var path = PathOf(artifactId);
        return File.Exists(path) ? await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false) : null;
    }

    public Task DeleteAsync(Guid artifactId, CancellationToken ct)
    {
        var path = PathOf(artifactId);
        if (File.Exists(path))
            File.Delete(path);
        return Task.CompletedTask;
    }
}

/// <summary>Python V3 routes (edit, refine, render, requirements check) over the authenticated internal client.</summary>
internal sealed class V3ComputeClient(PythonServiceClient python) : IV3ComputePort
{
    public async Task<V3EditComputeResult> EditAsync(string geometryJson, string baseIntegrityHash, IReadOnlyList<JsonElement> operations,
        JsonElement? requirements, IReadOnlyDictionary<string, string>? slotOfSpace, CancellationToken ct)
    {
        var raw = await Post("internal/v3/plans/edit", new
        {
            schemaVersion = "captain-plan-edit/3", geometry = JsonDocument.Parse(geometryJson).RootElement, baseIntegrityHash,
            operations, requirements, slotOfSpace = slotOfSpace ?? new Dictionary<string, string>(),
        }, ct).ConfigureAwait(false);
        try
        {
            var accepted = raw.GetProperty("status").GetString() == "ACCEPTED";
            return new V3EditComputeResult(raw.GetProperty("status").GetString()!, Findings(raw, "rejections"), Findings(raw, "warnings"),
                raw.GetProperty("changes").EnumerateArray().Select(c => c.GetString() ?? "").ToList(),
                accepted ? raw.GetProperty("geometry").GetRawText() : null,
                accepted ? raw.GetProperty("integrityHash").GetString() : null,
                accepted ? raw.GetProperty("geometry").GetProperty("parentIntegrityHash").GetString() : null,
                accepted ? raw.GetProperty("revision").GetInt32() : null,
                raw.TryGetProperty("diff", out var d) ? d.Clone() : null);
        }
        catch (Exception e) when (e is KeyNotFoundException or InvalidOperationException or FormatException)
        {
            throw new V3DependencyException("MALFORMED_RESPONSE");
        }
    }

    public Task<JsonElement> RefineAsync(string geometryJson, string baseIntegrityHash, string request, JsonElement? requirements,
        IReadOnlyDictionary<string, string>? slotOfSpace, CancellationToken ct) =>
        Post("internal/v3/plans/refine", new
        {
            schemaVersion = "captain-plan-refine/3", geometry = JsonDocument.Parse(geometryJson).RootElement, baseIntegrityHash, request,
            requirements, slotOfSpace = slotOfSpace ?? new Dictionary<string, string>(),
        }, ct);

    public Task<JsonElement> ValidateRegulationAsync(string geometryJson, JsonElement regulationContext, CancellationToken ct) =>
        Post("internal/v3/regulations/validate", new
        {
            schemaVersion = "captain-regulation-validate/3", geometry = JsonDocument.Parse(geometryJson).RootElement,
            land = regulationContext.GetProperty("land"), regulation = regulationContext.GetProperty("regulation"),
            parkingSpaces = regulationContext.TryGetProperty("parkingSpaces", out var p) && p.ValueKind == JsonValueKind.Number ? p.GetInt32() : (int?)null,
        }, ct);

    public async Task<RenderResult> RenderAsync(string geometryJson, string projectName, DateOnly drawingDate, IReadOnlyList<string> kinds,
        JsonElement? evidence, JsonElement? regulationContext, CancellationToken ct)
    {
        var files = new List<RenderedArtifact>();
        string? version = null, hash = null;
        var revision = 0;
        foreach (var kind in kinds) // one kind per request keeps each response well under the 4 MiB response limit
        {
            var raw = await Post("internal/v3/drawings/render", new
            {
                schemaVersion = "captain-drawings-render/3", geometry = JsonDocument.Parse(geometryJson).RootElement, projectName,
                drawingDate = drawingDate.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), kinds = new[] { kind },
                evidence, regulation = regulationContext,
            }, ct).ConfigureAwait(false);
            version = raw.GetProperty("drawingsVersion").GetString();
            hash = raw.GetProperty("geometryHash").GetString();
            revision = raw.GetProperty("revision").GetInt32();
            foreach (var a in raw.GetProperty("artifacts").EnumerateArray())
            {
                files.Add(new RenderedArtifact(a.GetProperty("kind").GetString()!, a.GetProperty("fileName").GetString()!,
                    a.GetProperty("mediaType").GetString()!, a.GetProperty("sizeBytes").GetInt64(), a.GetProperty("sha256").GetString()!,
                    Convert.FromBase64String(a.GetProperty("contentBase64").GetString()!)));
            }
        }
        return new RenderResult(version ?? "unknown", hash ?? "", revision, files);
    }

    public Task<JsonElement> CheckRequirementsAsync(JsonElement requirements, JsonElement rooms, int floorCount, CancellationToken ct) =>
        Post("internal/v3/requirements/check", new { schemaVersion = "captain-requirements-check/3", requirements, rooms, floorCount }, ct);

    private async Task<JsonElement> Post(string path, object body, CancellationToken ct)
    {
        try
        {
            var raw = await python.PostJsonVerifiedAsync<object, JsonElement>(path, body, (_, _) => true, ct).ConfigureAwait(false);
            return raw.Clone();
        }
        catch (DependencyFailureException failure)
        {
            throw new V3DependencyException("DEPENDENCY_" + failure.Kind.ToString().ToUpperInvariant());
        }
    }

    private static IReadOnlyList<V3Finding> Findings(JsonElement raw, string name) =>
        raw.GetProperty(name).EnumerateArray().Select(f => new V3Finding(f.GetProperty("code").GetString()!,
            f.TryGetProperty("detail", out var d) ? d.GetString() : null,
            f.TryGetProperty("ref", out var r) && r.ValueKind == JsonValueKind.String ? r.GetString() : null)).ToList();
}

/// <summary>Holds the <c>v3</c> block of the most recent V3 generation run in this DI scope (job execution scope).</summary>
internal sealed class V3RunCapture
{
    public JsonElement? LastV3Block { get; set; }

    /// <summary>The V3 response contract of the last run (bm-generation-result/3): status, stable reason code,
    /// category and the message that is safe to show a customer. Null when the run did not take the V3 path.</summary>
    public V3RunOutcome? LastV3Outcome { get; set; }

    /// <summary>{land, regulation, parkingSpaces} sent with that run, kept with revision 1 for per-revision evidence.</summary>
    public string? LastRegulationContextJson { get; set; }

    /// <summary>The planning inputs that run was made from, kept with its outcome so outdated layouts can be told apart.</summary>
    public BuildMind.Application.Features.Planning.PlanningInputStamp? LastInputStamp { get; set; }

    /// <summary>Correlation id sent with the run so one generation can be followed across python, API and logs.</summary>
    public string? CorrelationId { get; set; }

    /// <summary>Wall-clock budget sent to the engine; exceeding it ends the run as a timeout, not a hang.</summary>
    public double? TimeLimitSeconds { get; set; }
}

/// <summary>Seeds revision 1 of each accepted V3 plan from the geometry the V3 engine produced in the same run.</summary>
internal sealed class V3GenerationResultSink(
    V3RunCapture capture, IV3PlanRevisionStore revisions, BuildMindDbContext db, TimeProvider time) : IV3GenerationResultSink
{
    private string Stamped(JsonElement block)
    {
        if (capture.LastInputStamp is not { } stamp) return block.GetRawText();
        var node = System.Text.Json.Nodes.JsonObject.Create(block)!;
        node[EfPlanningInputStampStore.Property] = JsonSerializer.SerializeToNode(stamp, JsonSerializerOptions.Web);
        return node.ToJsonString();
    }

    public async Task StoreAsync(Guid ownerId, Guid projectId, Guid jobId, IReadOnlyList<Guid> planIds, CancellationToken ct)
    {
        if (capture.LastV3Block is not { } block)
            return;
        // Every V3 run records its outcome, so a refusal is explained rather than silently empty (WP08).
        if (capture.LastV3Outcome is { } outcome
            && !await db.Set<GenerationOutcomeV3Record>().AsNoTracking().AnyAsync(o => o.JobId == jobId, ct).ConfigureAwait(false))
            db.Add(new GenerationOutcomeV3Record
            {
                JobId = jobId, OwnerId = ownerId, ProjectId = projectId, ContractVersion = outcome.ContractVersion,
                EngineVersion = outcome.EngineVersion, Status = outcome.Status, ReasonCode = outcome.ReasonCode,
                ReasonCategory = outcome.ReasonCategory, CustomerMessage = outcome.CustomerMessage,
                FeasibleDistinctConcepts = outcome.FeasibleDistinctConcepts, EvidenceStatus = outcome.EvidenceStatus,
                CorrelationId = outcome.CorrelationId, PayloadJson = Stamped(block), CreatedAtUtc = time.GetUtcNow().UtcDateTime,
            });
        if (!block.TryGetProperty("alternatives", out var alts) || alts.ValueKind != JsonValueKind.Array)
        {
            if (db.ChangeTracker.HasChanges())
                await db.SaveChangesAsync(ct).ConfigureAwait(false);
            return;
        }
        var ordinal = 0;
        var stored = await db.Set<GenerationAlternativeV3Record>().AsNoTracking()
            .AnyAsync(a => a.JobId == jobId, ct).ConfigureAwait(false);
        foreach (var alt in alts.EnumerateArray())
        {
            var planId = Guid.Parse(alt.GetProperty("planId").GetString()!);
            if (!planIds.Contains(planId))
                continue;
            if (!stored)
                db.Add(new GenerationAlternativeV3Record
                {
                    Id = Guid.NewGuid(), OwnerId = ownerId, ProjectId = projectId, JobId = jobId, PlanId = planId,
                    AlternativeId = alt.TryGetProperty("alternativeId", out var aid) ? aid.GetString() ?? planId.ToString() : planId.ToString(),
                    Strategy = alt.GetProperty("strategy").GetString() ?? string.Empty,
                    Footprint = alt.TryGetProperty("footprint", out var fp) ? fp.GetString() ?? string.Empty : string.Empty,
                    Ordinal = ordinal++, PayloadJson = alt.GetRawText(), CreatedAtUtc = time.GetUtcNow().UtcDateTime,
                });
            var geometry = alt.GetProperty("geometryV3");
            var hash = geometry.GetProperty("integrityHash").GetString()!;
            if (await revisions.GetLatestAsync(ownerId, projectId, planId, ct).ConfigureAwait(false) is not null)
                continue;
            await revisions.TryAppendAsync(new V3PlanRevision(Guid.NewGuid(), ownerId, projectId, planId, 1, hash, null, geometry.GetRawText(),
                "GENERATED", $"Generated by V3 job {jobId} ({alt.GetProperty("strategy").GetString()})", time.GetUtcNow().UtcDateTime)
                { RegulationContextJson = capture.LastRegulationContextJson }, 0, ct)
                .ConfigureAwait(false);
        }
        if (db.ChangeTracker.HasChanges())
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
    }
}

internal static class V3Hashing
{
    public static string Sha256Hex(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
}

internal sealed class EfArchitectReviewStore(BuildMindDbContext db) : IV3ArchitectReviewStore
{
    public async Task<bool> TryAddAsync(V3ArchitectReview r, CancellationToken ct)
    {
        db.Add(new ArchitectReviewV3Record
        {
            Id = r.Id, OwnerId = r.OwnerId, ArchitectId = r.ArchitectId, ProjectId = r.ProjectId, PlanId = r.PlanId, Revision = r.Revision,
            IntegrityHash = r.IntegrityHash, ArtifactJobId = r.ArtifactJobId, State = r.State, PolicyVersion = r.PolicyVersion,
            EntriesJson = JsonSerializer.Serialize(r.Entries), CreatedAtUtc = r.CreatedAtUtc, UpdatedAtUtc = r.UpdatedAtUtc, Version = r.Version,
        });
        try
        {
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            return true;
        }
        catch (DbUpdateException)
        {
            db.ChangeTracker.Clear();
            return false;
        }
    }

    public async Task<V3ArchitectReview?> GetAsync(Guid id, CancellationToken ct) =>
        Map(await db.Set<ArchitectReviewV3Record>().AsNoTracking().FirstOrDefaultAsync(r => r.Id == id, ct).ConfigureAwait(false));

    public async Task<IReadOnlyList<V3ArchitectReview>> ListForArchitectAsync(Guid architectId, CancellationToken ct) =>
        (await db.Set<ArchitectReviewV3Record>().AsNoTracking().Where(r => r.ArchitectId == architectId)
            .OrderByDescending(r => r.UpdatedAtUtc).Take(200).ToListAsync(ct).ConfigureAwait(false)).Select(r => Map(r)!).ToList();

    public async Task<IReadOnlyList<V3ArchitectReview>> ListForOwnerAsync(Guid ownerId, Guid projectId, CancellationToken ct) =>
        (await db.Set<ArchitectReviewV3Record>().AsNoTracking().Where(r => r.OwnerId == ownerId && r.ProjectId == projectId)
            .OrderByDescending(r => r.UpdatedAtUtc).Take(200).ToListAsync(ct).ConfigureAwait(false)).Select(r => Map(r)!).ToList();

    public async Task<bool> TryUpdateAsync(V3ArchitectReview u, long expectedVersion, CancellationToken ct)
    {
        var entries = JsonSerializer.Serialize(u.Entries);
        return await db.Set<ArchitectReviewV3Record>().Where(r => r.Id == u.Id && r.Version == expectedVersion)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.State, u.State).SetProperty(r => r.EntriesJson, entries)
                .SetProperty(r => r.UpdatedAtUtc, u.UpdatedAtUtc).SetProperty(r => r.Version, u.Version), ct).ConfigureAwait(false) == 1;
    }

    private static V3ArchitectReview? Map(ArchitectReviewV3Record? r) => r is null ? null :
        new V3ArchitectReview(r.Id, r.OwnerId, r.ArchitectId, r.ProjectId, r.PlanId, r.Revision, r.IntegrityHash, r.ArtifactJobId, r.State,
            r.PolicyVersion, JsonSerializer.Deserialize<List<V3ReviewEntry>>(r.EntriesJson) ?? [], r.CreatedAtUtc, r.UpdatedAtUtc, r.Version);
}

internal sealed class PrincipalArchitectDirectory(BuildMind.Application.Features.Administration.IPrincipalDirectory principals,
    BuildMindDbContext context) : IV3ArchitectDirectory
{
    public Task<Guid?> FindEligibleUserByRecipientAsync(Guid recipientId, CancellationToken ct) =>
        MySqlArchitectPortalStore.EligibleUserAsync(context, recipientId, ct);

    public async Task<bool> IsActiveArchitectAsync(Guid userId, CancellationToken ct) =>
        (await principals.GetAsync(userId, ct).ConfigureAwait(false))?.IsArchitect == true;
}

/// <summary>Structural pre-registration check of a bm-rule/3.0 payload by the Python V3 contract (not legal verification).</summary>
public sealed class V3RuleChecker
{
    private readonly PythonServiceClient _python;

    internal V3RuleChecker(PythonServiceClient python) => _python = python;

    public async Task<JsonElement> CheckAsync(JsonElement payload, CancellationToken ct) =>
        (await _python.PostJsonVerifiedAsync<object, JsonElement>("internal/v3/rules/check", payload, (_, _) => true, ct).ConfigureAwait(false)).Clone();
}

/// <summary>WP08 / BL-18: the versioned outcome every V3 generation path reports, whatever happened.</summary>
internal sealed record V3RunOutcome(string ContractVersion, string EngineVersion, string Status, string? ReasonCode,
    string ReasonCategory, string CustomerMessage, int FeasibleDistinctConcepts,
    IReadOnlyDictionary<string, string> RejectedStrategies, IReadOnlyList<string> RejectedAfterValidation,
    string? EvidenceStatus, string? CorrelationId)
{
    public static V3RunOutcome? From(JsonElement? block)
    {
        if (block is not { ValueKind: JsonValueKind.Object } v3 || !v3.TryGetProperty("contractVersion", out var contract))
            return null;
        string? Text(string name) => v3.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;
        var rejected = new Dictionary<string, string>(StringComparer.Ordinal);
        if (v3.TryGetProperty("rejectedStrategies", out var rs) && rs.ValueKind == JsonValueKind.Object)
            foreach (var entry in rs.EnumerateObject())
                rejected[entry.Name] = entry.Value.GetString() ?? string.Empty;
        var after = v3.TryGetProperty("rejectedAfterValidation", out var ra) && ra.ValueKind == JsonValueKind.Array
            ? ra.EnumerateArray().Select(x => x.GetString() ?? string.Empty).ToList()
            : [];
        var engine = v3.TryGetProperty("engine", out var e) && e.TryGetProperty("engineVersion", out var ev)
            ? ev.GetString() ?? string.Empty
            : string.Empty;
        return new V3RunOutcome(contract.GetString() ?? string.Empty, engine, Text("status") ?? "UNKNOWN", Text("reasonCode"),
            Text("reasonCategory") ?? "INTERNAL", Text("customerMessage") ?? string.Empty,
            v3.TryGetProperty("feasibleDistinctConcepts", out var f) && f.ValueKind == JsonValueKind.Number ? f.GetInt32() : 0,
            rejected, after, Text("evidenceStatus"), Text("correlationId"));
    }
}

/// <summary>
/// Builds the envelope request of a project (WP06) from persisted, customer-confirmed data only: the latest land
/// revision of the project, the edge roles the customer reviewed and the published approved rules. A project whose
/// land or edge roles are not confirmed yet produces no request, so the customer is told what is missing instead of
/// being shown an envelope computed from assumptions.
/// </summary>
internal sealed class EfV3ProjectContextPort(
    BuildMindDbContext db, ApprovedRuleVersionStore rules, V3Options options, TimeProvider time) : IV3ProjectContextPort
{
    public async Task<JsonElement?> GetEnvelopeRequestAsync(Guid ownerId, Guid projectId, CancellationToken ct)
    {
        var land = await LatestLandAsync(ownerId, projectId, ct).ConfigureAwait(false);
        if (land is null)
            return null;
        var rows = await db.Set<LandEdgeRoleRecord>().AsNoTracking()
            .Where(r => r.LandRevisionId == land.Id && r.ProjectId == projectId).ToListAsync(ct).ConfigureAwait(false);
        var reviewed = rows.ToDictionary(r => r.EdgeId, r => r.Role);
        var roles = SiteContextV3Mapper.EnvelopeEdgeRoles(land.LandJson, land.FrameJson, reviewed);
        // Every ring edge must carry a role the customer confirmed; one UNKNOWN edge (unreviewed, unmatched or ambiguous)
        // makes the envelope unanswerable. Roles are never inferred.
        if (roles.Count == 0 || roles.Contains("UNKNOWN"))
            return null;
        var request = new JsonObject
        {
            ["schemaVersion"] = "captain-envelope-evaluate/3",
            ["projectId"] = projectId.ToString(),
            ["landRevisionId"] = land.Id.ToString(),
            ["land"] = JsonNode.Parse(land.LandJson),
            ["site"] = new JsonObject
            {
                ["northBearingDeg"] = LandEdgeRoleService.NorthOf(rows) ?? SiteContextV3Mapper.GridNorthBearing(Crs(land.FrameJson)),
                ["boundaryProvenance"] = "USER_ESTIMATED",
                ["edgeRoles"] = new JsonArray([.. roles.Select(r => (JsonNode)r)]),
                ["exclusions"] = new JsonArray(),
                ["roadCentrelines"] = new JsonArray(),
            },
            ["regulation"] = new JsonObject
            {
                ["jurisdictionId"] = options.JurisdictionId,
                ["onDate"] = DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime).ToString("yyyy-MM-dd"),
                ["buildingUse"] = "RESIDENTIAL", // same context generation sends (V3GenerationContextProvider): building use, no building type
                ["rules"] = JsonNode.Parse(JsonSerializer.Serialize(
                    await rules.PublishedPayloadsAsync(ct).ConfigureAwait(false))),
            },
        };
        return JsonSerializer.Deserialize<JsonElement>(request.ToJsonString());
    }

    public async Task<(Guid LandRevisionId, string RuleSetVersion)?> GetRevisionBindingAsync(Guid ownerId, Guid projectId,
        CancellationToken ct)
    {
        var land = await LatestLandAsync(ownerId, projectId, ct).ConfigureAwait(false);
        return land is null ? null : (land.Id, await rules.PublishedSetVersionAsync(ct).ConfigureAwait(false));
    }

    private sealed record LandRow(Guid Id, string LandJson, string? FrameJson);

    private Task<LandRow?> LatestLandAsync(Guid ownerId, Guid projectId, CancellationToken ct) =>
        db.Set<LandRevisionRecord>().AsNoTracking()
            .Where(l => l.ProjectId == projectId
                && db.Set<ProjectRecord>().Any(p => p.Id == projectId && p.OwnerId == ownerId))
            .OrderByDescending(l => l.RevisionNumber)
            .Select(l => new LandRow(l.Id, l.LandJson, l.FrameJson))
            .FirstOrDefaultAsync(ct);

    private static string? Crs(string? frameJson)
    {
        if (frameJson is null) return null;
        using var document = JsonDocument.Parse(frameJson);
        return document.RootElement.TryGetProperty("frame", out var f) && f.TryGetProperty("crs", out var c)
            && c.ValueKind == JsonValueKind.String ? c.GetString() : null;
    }
}

/// <summary>Evaluates one project's buildable envelope through the Python V3 contract.</summary>
internal sealed class PythonV3EnvelopePort(PythonServiceClient python) : IV3EnvelopePort
{
    public async Task<JsonElement> EvaluateEnvelopeAsync(JsonElement request, CancellationToken ct) =>
        (await python.PostJsonVerifiedAsync<JsonElement, JsonElement>("internal/v3/envelope/evaluate", request,
            (_, _) => true, ct).ConfigureAwait(false)).Clone();
}

/// <summary>Reads back what a finished V3 generation job produced, owner-scoped (WP07, WP08).</summary>
internal sealed class EfV3GenerationReadPort(BuildMindDbContext db) : IV3GenerationReadPort
{
    public async Task<JsonElement?> GetOutcomeAsync(Guid ownerId, Guid projectId, Guid jobId, CancellationToken ct)
    {
        var row = await db.Set<GenerationOutcomeV3Record>().AsNoTracking()
            .Where(o => o.OwnerId == ownerId && o.ProjectId == projectId && o.JobId == jobId)
            .Select(o => new { o.ContractVersion, o.EngineVersion, o.Status, o.ReasonCode, o.ReasonCategory,
                o.CustomerMessage, o.FeasibleDistinctConcepts, o.EvidenceStatus, o.CorrelationId, o.PayloadJson })
            .FirstOrDefaultAsync(ct).ConfigureAwait(false);
        if (row is null)
            return null;
        var view = new JsonObject
        {
            ["contractVersion"] = row.ContractVersion,
            ["engineVersion"] = row.EngineVersion,
            ["status"] = row.Status,
            ["reasonCode"] = row.ReasonCode,
            ["reasonCategory"] = row.ReasonCategory,
            ["customerMessage"] = row.CustomerMessage,
            ["feasibleDistinctConcepts"] = row.FeasibleDistinctConcepts,
            ["evidenceStatus"] = row.EvidenceStatus,
            ["correlationId"] = row.CorrelationId,
            ["detail"] = JsonNode.Parse(row.PayloadJson),
        };
        return JsonSerializer.Deserialize<JsonElement>(view.ToJsonString());
    }

    public async Task<JsonElement?> GetV3BlockAsync(Guid ownerId, Guid projectId, Guid jobId, CancellationToken ct)
    {
        var rows = await db.Set<GenerationAlternativeV3Record>().AsNoTracking()
            .Where(a => a.OwnerId == ownerId && a.ProjectId == projectId && a.JobId == jobId)
            .OrderBy(a => a.Ordinal).Select(a => a.PayloadJson).ToListAsync(ct).ConfigureAwait(false);
        if (rows.Count == 0)
            return null;
        var block = new JsonObject { ["alternatives"] = new JsonArray([.. rows.Select(r => JsonNode.Parse(r))]) };
        return JsonSerializer.Deserialize<JsonElement>(block.ToJsonString());
    }
}
