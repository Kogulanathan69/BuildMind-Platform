using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace BuildMind.Application.Features.V3;

/// <summary>
/// Authoritative V3 editing (WP09) and refinement confirmation (WP10). Every material edit is validated by the Python
/// service against the exact stored revision; accepted results become a new immutable revision only if nobody else
/// wrote one in between (optimistic concurrency). A rejected edit, an unavailable service or a stale revision never
/// changes the stored geometry.
/// </summary>
public sealed class V3PlanEditingService(
    IV3PlanRevisionStore revisions,
    IV3ComputePort compute,
    IV3RefinementProposalStore proposals,
    TimeProvider time)
{
    public const int MaxOperations = 20;
    public const int MaxRequestChars = 500;

    public static readonly IReadOnlySet<string> Operations = new HashSet<string>(StringComparer.Ordinal)
    {
        "MOVE_WALL", "RESIZE_ROOM", "SET_ROOM_DIMENSION", "MOVE_OPENING", "RESIZE_OPENING", "SWAP_ROOMS", "RENAME_ROOM",
        "MOVE_FURNITURE", "ROTATE_FURNITURE", "SET_STAIR_TYPE",
    };

    /// <summary>Per-rule regulation evidence for one owned revision, recomputed and bound to its integrity hash.</summary>
    public async Task<V3Outcome<JsonElement>> EvidenceAsync(Guid ownerId, Guid projectId, Guid planId, int revision, CancellationToken cancellationToken)
    {
        var rev = await revisions.GetAsync(ownerId, projectId, planId, revision, cancellationToken).ConfigureAwait(false);
        if (rev is null)
            return V3Outcome<JsonElement>.Fail(V3Status.NotFound, "REVISION_NOT_FOUND");
        if (rev.RegulationContextJson is null)
            return V3Outcome<JsonElement>.Fail(V3Status.Conflict, "REGULATION_CONTEXT_NOT_CAPTURED");
        JsonElement report;
        try
        {
            report = await compute.ValidateRegulationAsync(rev.GeometryJson, JsonDocument.Parse(rev.RegulationContextJson).RootElement.Clone(),
                cancellationToken).ConfigureAwait(false);
        }
        catch (V3DependencyException failure)
        {
            return V3Outcome<JsonElement>.Fail(V3Status.Unavailable, failure.Code);
        }
        if (!report.TryGetProperty("geometryIntegrityHash", out var h) || h.GetString() != rev.IntegrityHash)
            return V3Outcome<JsonElement>.Fail(V3Status.Unavailable, "EVIDENCE_NOT_FOR_THIS_REVISION");
        return V3Outcome<JsonElement>.Ok(report);
    }

    public async Task<V3Outcome<V3PlanEditResult>> EditAsync(Guid ownerId, Guid projectId, Guid planId, int expectedRevision,
        IReadOnlyList<JsonElement> operations, JsonElement? requirements, IReadOnlyDictionary<string, string>? slotOfSpace,
        CancellationToken cancellationToken, string source = "EDITED")
    {
        var invalid = ValidateOperations(operations);
        if (invalid is not null)
            return V3Outcome<V3PlanEditResult>.Fail(V3Status.Invalid, invalid);
        var current = await revisions.GetLatestAsync(ownerId, projectId, planId, cancellationToken).ConfigureAwait(false);
        if (current is null)
            return V3Outcome<V3PlanEditResult>.Fail(V3Status.NotFound, "PLAN_NOT_FOUND");
        if (current.Revision != expectedRevision)
            return V3Outcome<V3PlanEditResult>.Fail(V3Status.Conflict, "STALE_REVISION",
                $"The plan is at revision {current.Revision}; reload before editing.");
        V3EditComputeResult result;
        try
        {
            result = await compute.EditAsync(current.GeometryJson, current.IntegrityHash, operations, requirements, slotOfSpace,
                cancellationToken).ConfigureAwait(false);
        }
        catch (V3DependencyException failure)
        {
            return V3Outcome<V3PlanEditResult>.Fail(V3Status.Unavailable, failure.Code);
        }
        if (!string.Equals(result.Status, "ACCEPTED", StringComparison.Ordinal))
            return V3Outcome<V3PlanEditResult>.Ok(new V3PlanEditResult("REJECTED", null, result.Rejections, result.Warnings,
                result.Changes, result.Diff));
        if (result.GeometryJson is null || result.IntegrityHash is null || result.Revision != current.Revision + 1
            || !string.Equals(result.ParentIntegrityHash, current.IntegrityHash, StringComparison.Ordinal))
            return V3Outcome<V3PlanEditResult>.Fail(V3Status.Unavailable, "EDIT_RESULT_INCONSISTENT");
        var next = new V3PlanRevision(Guid.NewGuid(), ownerId, projectId, planId, current.Revision + 1, result.IntegrityHash,
            current.IntegrityHash, result.GeometryJson, source, string.Join("; ", result.Changes).Truncate(500),
            time.GetUtcNow().UtcDateTime) { RegulationContextJson = current.RegulationContextJson };
        if (!await revisions.TryAppendAsync(next, current.Revision, cancellationToken).ConfigureAwait(false))
            return V3Outcome<V3PlanEditResult>.Fail(V3Status.Conflict, "STALE_REVISION", "Another change was saved first.");
        return V3Outcome<V3PlanEditResult>.Ok(new V3PlanEditResult("ACCEPTED", next, [], result.Warnings, result.Changes, result.Diff));
    }

    public static string? ValidateOperations(IReadOnlyList<JsonElement> operations)
    {
        if (operations is null || operations.Count is 0 or > MaxOperations)
            return "OPERATIONS_COUNT_INVALID";
        foreach (var op in operations)
        {
            if (op.ValueKind != JsonValueKind.Object || !op.TryGetProperty("op", out var name)
                || name.ValueKind != JsonValueKind.String || !Operations.Contains(name.GetString()!))
                return "OPERATION_UNSUPPORTED";
        }
        return null;
    }

    /// <summary>Interprets a request into validated proposals and stores them for confirmation (nothing is applied).</summary>
    public async Task<V3Outcome<V3RefinementResult>> RefineAsync(Guid ownerId, Guid projectId, Guid planId, int expectedRevision,
        string request, JsonElement? requirements, IReadOnlyDictionary<string, string>? slotOfSpace, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request) || request.Length > MaxRequestChars)
            return V3Outcome<V3RefinementResult>.Fail(V3Status.Invalid, "REQUEST_TEXT_INVALID");
        var current = await revisions.GetLatestAsync(ownerId, projectId, planId, cancellationToken).ConfigureAwait(false);
        if (current is null)
            return V3Outcome<V3RefinementResult>.Fail(V3Status.NotFound, "PLAN_NOT_FOUND");
        if (current.Revision != expectedRevision)
            return V3Outcome<V3RefinementResult>.Fail(V3Status.Conflict, "STALE_REVISION");
        JsonElement raw;
        try
        {
            raw = await compute.RefineAsync(current.GeometryJson, current.IntegrityHash, request.Trim(), requirements, slotOfSpace,
                cancellationToken).ConfigureAwait(false);
        }
        catch (V3DependencyException failure)
        {
            return V3Outcome<V3RefinementResult>.Fail(V3Status.Unavailable, failure.Code);
        }
        var interpreter = raw.GetProperty("interpreter").GetString() ?? "unknown";
        var now = time.GetUtcNow().UtcDateTime;
        var stored = new List<V3RefinementProposal>();
        foreach (var p in raw.GetProperty("proposals").EnumerateArray())
        {
            var kind = p.GetProperty("kind").GetString()!;
            stored.Add(new V3RefinementProposal(p.GetProperty("proposalId").GetString()!, ownerId, projectId, planId, current.Revision,
                current.IntegrityHash, kind, p.GetProperty("title").GetString() ?? kind, request.Trim(), interpreter,
                p.TryGetProperty("operations", out var ops) ? ops.GetRawText() : null,
                p.TryGetProperty("resultIntegrityHash", out var h) ? h.GetString() : null,
                p.TryGetProperty("requirementsPatch", out var patch) ? patch.GetRawText() : null, "PROPOSED", now));
        }
        if (stored.Count > 0)
            await proposals.AddAsync(stored, cancellationToken).ConfigureAwait(false);
        return V3Outcome<V3RefinementResult>.Ok(new V3RefinementResult(raw.GetProperty("status").GetString()!, interpreter,
            raw.TryGetProperty("languageModelUsed", out var lm) && lm.GetBoolean(), raw));
    }

    /// <summary>Customer confirmation. A geometry proposal is re-applied to the exact base revision and persisted only if the
    /// validated result has the hash that was previewed; a requirements proposal returns its patch for regeneration.</summary>
    public async Task<V3Outcome<V3PlanEditResult>> ConfirmAsync(Guid ownerId, Guid projectId, Guid planId, string proposalId,
        CancellationToken cancellationToken)
    {
        var proposal = await proposals.GetAsync(ownerId, projectId, planId, proposalId, cancellationToken).ConfigureAwait(false);
        if (proposal is null)
            return V3Outcome<V3PlanEditResult>.Fail(V3Status.NotFound, "PROPOSAL_NOT_FOUND");
        if (proposal.State != "PROPOSED")
            return V3Outcome<V3PlanEditResult>.Fail(V3Status.Conflict, "PROPOSAL_ALREADY_DECIDED");
        if (proposal.Kind != "GEOMETRY_EDIT" || proposal.OperationsJson is null)
            return V3Outcome<V3PlanEditResult>.Fail(V3Status.Rejected, "PROPOSAL_REQUIRES_REGENERATION", proposal.RequirementsPatchJson);
        var ops = JsonSerializer.Deserialize<List<JsonElement>>(proposal.OperationsJson) ?? [];
        var current = await revisions.GetLatestAsync(ownerId, projectId, planId, cancellationToken).ConfigureAwait(false);
        if (current is null || current.Revision != proposal.BaseRevision || current.IntegrityHash != proposal.BaseIntegrityHash)
        {
            await proposals.TrySetStateAsync(proposal, "PROPOSED", "SUPERSEDED", cancellationToken).ConfigureAwait(false);
            return V3Outcome<V3PlanEditResult>.Fail(V3Status.Conflict, "PROPOSAL_STALE");
        }
        V3EditComputeResult check;
        try
        {
            check = await compute.EditAsync(current.GeometryJson, current.IntegrityHash, ops, null, null, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (V3DependencyException failure)
        {
            return V3Outcome<V3PlanEditResult>.Fail(V3Status.Unavailable, failure.Code);
        }
        if (check.Status != "ACCEPTED" || check.IntegrityHash != proposal.ResultIntegrityHash)
            return V3Outcome<V3PlanEditResult>.Fail(V3Status.Conflict, "PROPOSAL_RESULT_CHANGED",
                "The validated result differs from the preview; nothing was saved.");
        if (!await proposals.TrySetStateAsync(proposal, "PROPOSED", "ACCEPTED", cancellationToken).ConfigureAwait(false))
            return V3Outcome<V3PlanEditResult>.Fail(V3Status.Conflict, "PROPOSAL_ALREADY_DECIDED");
        var next = new V3PlanRevision(Guid.NewGuid(), ownerId, projectId, planId, current.Revision + 1, check.IntegrityHash!,
            current.IntegrityHash, check.GeometryJson!, "REFINED", $"{proposal.Title} (proposal {proposal.ProposalId})".Truncate(500),
            time.GetUtcNow().UtcDateTime) { RegulationContextJson = current.RegulationContextJson };
        if (!await revisions.TryAppendAsync(next, current.Revision, cancellationToken).ConfigureAwait(false))
            return V3Outcome<V3PlanEditResult>.Fail(V3Status.Conflict, "STALE_REVISION");
        return V3Outcome<V3PlanEditResult>.Ok(new V3PlanEditResult("ACCEPTED", next, [], check.Warnings, check.Changes, check.Diff));
    }

    public async Task<V3Outcome<bool>> DeclineAsync(Guid ownerId, Guid projectId, Guid planId, string proposalId, CancellationToken token)
    {
        var proposal = await proposals.GetAsync(ownerId, projectId, planId, proposalId, token).ConfigureAwait(false);
        if (proposal is null)
            return V3Outcome<bool>.Fail(V3Status.NotFound, "PROPOSAL_NOT_FOUND");
        return await proposals.TrySetStateAsync(proposal, "PROPOSED", "REJECTED", token).ConfigureAwait(false)
            ? V3Outcome<bool>.Ok(true)
            : V3Outcome<bool>.Fail(V3Status.Conflict, "PROPOSAL_ALREADY_DECIDED");
    }
}

/// <summary>
/// Server-side drawing artifacts (WP11): idempotent jobs bound to an immutable revision, bounded retries, cancellation,
/// per-owner storage limits, checksum verification on store and download, retention. Downloads are authorised by
/// owner on the server and never reveal storage locations.
/// </summary>
public sealed class ArtifactJobService(
    IV3PlanRevisionStore revisions,
    IArtifactJobStore jobs,
    IArtifactRecordStore records,
    IArtifactBlobStore blobs,
    IV3ComputePort compute,
    ArtifactOptions options,
    TimeProvider time)
{
    public async Task<V3Outcome<ArtifactJob>> CreateAsync(Guid ownerId, Guid projectId, Guid planId, int revision,
        IReadOnlyList<string> kinds, string idempotencyKey, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(idempotencyKey) || idempotencyKey.Length is < 8 or > 64
            || !idempotencyKey.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
            return V3Outcome<ArtifactJob>.Fail(V3Status.Invalid, "IDEMPOTENCY_KEY_INVALID");
        if (kinds is null || kinds.Count == 0 || kinds.Any(k => !ArtifactKinds.All.Contains(k)) || kinds.Distinct().Count() != kinds.Count)
            return V3Outcome<ArtifactJob>.Fail(V3Status.Invalid, "ARTIFACT_KINDS_INVALID");
        var ordered = kinds.OrderBy(k => k, StringComparer.Ordinal).ToArray();
        var existing = await jobs.FindByIdempotencyKeyAsync(ownerId, idempotencyKey, cancellationToken).ConfigureAwait(false);
        if (existing is not null)
        {
            return existing.ProjectId == projectId && existing.PlanId == planId && existing.Revision == revision
                && existing.Kinds.SequenceEqual(ordered)
                ? V3Outcome<ArtifactJob>.Ok(existing)
                : V3Outcome<ArtifactJob>.Fail(V3Status.Conflict, "IDEMPOTENCY_KEY_REUSED");
        }
        var target = await revisions.GetAsync(ownerId, projectId, planId, revision, cancellationToken).ConfigureAwait(false);
        if (target is null)
            return V3Outcome<ArtifactJob>.Fail(V3Status.NotFound, "REVISION_NOT_FOUND");
        if (await records.TotalBytesAsync(ownerId, cancellationToken).ConfigureAwait(false) >= options.MaxBytesPerOwner)
            return V3Outcome<ArtifactJob>.Fail(V3Status.Rejected, "STORAGE_LIMIT_REACHED");
        var job = new ArtifactJob(Guid.NewGuid(), ownerId, projectId, planId, revision, target.IntegrityHash, ordered, idempotencyKey,
            ArtifactJobStates.Queued, 0, false, 0, null, time.GetUtcNow().UtcDateTime, null, null, 1);
        if (!await jobs.TryAddAsync(job, cancellationToken).ConfigureAwait(false))
        {
            var raced = await jobs.FindByIdempotencyKeyAsync(ownerId, idempotencyKey, cancellationToken).ConfigureAwait(false);
            return raced is null ? V3Outcome<ArtifactJob>.Fail(V3Status.Conflict, "JOB_NOT_CREATED") : V3Outcome<ArtifactJob>.Ok(raced);
        }
        return V3Outcome<ArtifactJob>.Ok(job);
    }

    public async Task<V3Outcome<ArtifactJob>> CancelAsync(Guid ownerId, Guid jobId, CancellationToken cancellationToken)
    {
        var job = await jobs.GetAsync(ownerId, jobId, cancellationToken).ConfigureAwait(false);
        if (job is null)
            return V3Outcome<ArtifactJob>.Fail(V3Status.NotFound, "JOB_NOT_FOUND");
        if (job.State is ArtifactJobStates.Succeeded or ArtifactJobStates.Failed or ArtifactJobStates.Cancelled)
            return V3Outcome<ArtifactJob>.Fail(V3Status.Conflict, "JOB_ALREADY_FINISHED");
        var updated = job.State == ArtifactJobStates.Running
            ? job with { CancelRequested = true, Version = job.Version + 1 }
            : job with { State = ArtifactJobStates.Cancelled, CompletedAtUtc = time.GetUtcNow().UtcDateTime, Version = job.Version + 1 };
        return await jobs.TryUpdateAsync(updated, job.Version, cancellationToken).ConfigureAwait(false)
            ? V3Outcome<ArtifactJob>.Ok(updated)
            : V3Outcome<ArtifactJob>.Fail(V3Status.Conflict, "JOB_CHANGED");
    }

    /// <summary>Background step: claims and runs one due job. Returns false when there was nothing to do.</summary>
    public async Task<bool> ProcessNextAsync(string projectNameFallback, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow().UtcDateTime;
        var job = await jobs.ClaimNextAsync(now, cancellationToken).ConfigureAwait(false);
        if (job is null)
            return false;
        var revision = await revisions.GetAsync(job.OwnerId, job.ProjectId, job.PlanId, job.Revision, cancellationToken).ConfigureAwait(false);
        if (revision is null || revision.IntegrityHash != job.GeometryHash)
            return await Finish(job, ArtifactJobStates.Failed, "REVISION_UNAVAILABLE", cancellationToken).ConfigureAwait(false);
        RenderResult rendered;
        try
        {
            // Per-rule evidence is recomputed by the renderer for this exact revision from the stored regulation context.
            JsonElement? regulation = revision.RegulationContextJson is { } rc ? JsonDocument.Parse(rc).RootElement.Clone() : null;
            rendered = await compute.RenderAsync(revision.GeometryJson, projectNameFallback, DateOnly.FromDateTime(now), job.Kinds, null,
                regulation, cancellationToken).ConfigureAwait(false);
        }
        catch (V3DependencyException failure)
        {
            if (job.Attempts >= options.MaxAttempts)
                return await Finish(job, ArtifactJobStates.Failed, failure.Code, cancellationToken).ConfigureAwait(false);
            var retry = job with
            {
                State = ArtifactJobStates.RetryWait, FailureCode = failure.Code, Version = job.Version + 1,
                NextAttemptAtUtc = now.AddSeconds(options.RetryDelaySeconds * Math.Pow(2, Math.Max(0, job.Attempts - 1))),
            };
            await jobs.TryUpdateAsync(retry, job.Version, cancellationToken).ConfigureAwait(false);
            return true;
        }
        var latest = await jobs.GetAsync(job.OwnerId, job.Id, cancellationToken).ConfigureAwait(false) ?? job;
        if (latest.CancelRequested)
            return await Finish(latest, ArtifactJobStates.Cancelled, null, cancellationToken).ConfigureAwait(false);
        if (rendered.GeometryHash != job.GeometryHash || rendered.Revision != job.Revision)
            return await Finish(latest, ArtifactJobStates.Failed, "GEOMETRY_HASH_MISMATCH", cancellationToken).ConfigureAwait(false);
        var total = await records.TotalBytesAsync(job.OwnerId, cancellationToken).ConfigureAwait(false);
        var done = 0;
        foreach (var file in rendered.Artifacts)
        {
            if (!job.Kinds.Contains(file.Kind) || file.Content.LongLength != file.SizeBytes || Sha256Hex(file.Content) != file.Sha256)
                return await Finish(latest, ArtifactJobStates.Failed, "ARTIFACT_CHECKSUM_MISMATCH", cancellationToken).ConfigureAwait(false);
            if (file.SizeBytes > options.MaxBytesPerFile || total + file.SizeBytes > options.MaxBytesPerOwner)
                return await Finish(latest, ArtifactJobStates.Failed, "STORAGE_LIMIT_REACHED", cancellationToken).ConfigureAwait(false);
            var id = Guid.NewGuid();
            await blobs.PutAsync(id, file.Content, cancellationToken).ConfigureAwait(false);
            await records.AddAsync(new ArtifactRecord(id, job.OwnerId, job.ProjectId, job.PlanId, job.Revision, job.GeometryHash, job.Id,
                file.Kind, SafeFileName(file.FileName), file.MediaType, file.SizeBytes, file.Sha256, rendered.DrawingsVersion, now,
                now.AddDays(options.RetentionDays)), cancellationToken).ConfigureAwait(false);
            total += file.SizeBytes;
            done++;
        }
        return await Finish(latest with { ArtifactsDone = done }, ArtifactJobStates.Succeeded, null, cancellationToken).ConfigureAwait(false);
    }

    private async Task<bool> Finish(ArtifactJob job, string state, string? code, CancellationToken token)
    {
        var current = await jobs.GetAsync(job.OwnerId, job.Id, token).ConfigureAwait(false) ?? job;
        var done = current with
        {
            State = state, FailureCode = code, ArtifactsDone = job.ArtifactsDone, CompletedAtUtc = time.GetUtcNow().UtcDateTime,
            Version = current.Version + 1,
        };
        await jobs.TryUpdateAsync(done, current.Version, token).ConfigureAwait(false);
        return true;
    }

    public async Task<V3Outcome<ArtifactDownload>> DownloadAsync(Guid ownerId, Guid artifactId, CancellationToken cancellationToken)
    {
        var record = await records.GetOwnedAsync(ownerId, artifactId, cancellationToken).ConfigureAwait(false);
        if (record is null || record.ExpiresAtUtc <= time.GetUtcNow().UtcDateTime)
            return V3Outcome<ArtifactDownload>.Fail(V3Status.NotFound, "ARTIFACT_NOT_FOUND");
        var content = await blobs.GetAsync(record.Id, cancellationToken).ConfigureAwait(false);
        if (content is null || content.LongLength != record.SizeBytes || Sha256Hex(content) != record.Sha256)
            return V3Outcome<ArtifactDownload>.Fail(V3Status.Unavailable, "ARTIFACT_INTEGRITY_FAILED");
        return V3Outcome<ArtifactDownload>.Ok(new ArtifactDownload(record, content));
    }

    public async Task<int> PurgeExpiredAsync(CancellationToken cancellationToken)
    {
        var expired = await records.ListExpiredAsync(time.GetUtcNow().UtcDateTime, 200, cancellationToken).ConfigureAwait(false);
        foreach (var r in expired)
        {
            await blobs.DeleteAsync(r.Id, cancellationToken).ConfigureAwait(false);
            await records.RemoveAsync(r.Id, cancellationToken).ConfigureAwait(false);
        }
        return expired.Count;
    }

    public static string Sha256Hex(byte[] content) => Convert.ToHexStringLower(SHA256.HashData(content));

    public static string SafeFileName(string name)
    {
        var leaf = Path.GetFileName(name ?? "artifact");
        var clean = new string(leaf.Where(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.').ToArray()).TrimStart('.');
        return string.IsNullOrEmpty(clean) ? "artifact.bin" : clean.Truncate(120);
    }
}

/// <summary>Customer requirements V3 (WP01): validated by the Python conflict check, stored as immutable revisions.</summary>
public sealed class RequirementsV3Service(IRequirementsV3Store store, IV3ProjectOwnership ownership, IV3ComputePort compute, TimeProvider time)
{
    public const int MaxPayloadBytes = 64 * 1024;

    public async Task<V3Outcome<RequirementsV3Revision>> SaveAsync(Guid ownerId, Guid projectId, int expectedRevision,
        JsonElement requirements, JsonElement rooms, int floorCount, CancellationToken cancellationToken)
    {
        if (!await ownership.OwnsAsync(ownerId, projectId, cancellationToken).ConfigureAwait(false))
            return V3Outcome<RequirementsV3Revision>.Fail(V3Status.NotFound, "PROJECT_NOT_FOUND");
        var payload = requirements.GetRawText();
        if (Encoding.UTF8.GetByteCount(payload) > MaxPayloadBytes || requirements.ValueKind != JsonValueKind.Object
            || !requirements.TryGetProperty("schemaVersion", out var sv) || sv.GetString() != "bm-requirements/3.0")
            return V3Outcome<RequirementsV3Revision>.Fail(V3Status.Invalid, "REQUIREMENTS_SCHEMA_INVALID");
        JsonElement check;
        try
        {
            check = await compute.CheckRequirementsAsync(requirements, rooms, floorCount, cancellationToken).ConfigureAwait(false);
        }
        catch (V3DependencyException failure)
        {
            return V3Outcome<RequirementsV3Revision>.Fail(V3Status.Unavailable, failure.Code);
        }
        var latest = await store.GetLatestAsync(ownerId, projectId, cancellationToken).ConfigureAwait(false);
        var current = latest?.Revision ?? 0;
        if (current != expectedRevision)
            return V3Outcome<RequirementsV3Revision>.Fail(V3Status.Conflict, "STALE_REVISION");
        var next = new RequirementsV3Revision(Guid.NewGuid(), ownerId, projectId, current + 1, payload,
            "sha256:" + ArtifactJobService.Sha256Hex(Encoding.UTF8.GetBytes(payload)), check.GetProperty("valid").GetBoolean(),
            check.GetProperty("conflicts").GetRawText(), time.GetUtcNow().UtcDateTime);
        return await store.TryAppendAsync(next, current, cancellationToken).ConfigureAwait(false)
            ? V3Outcome<RequirementsV3Revision>.Ok(next)
            : V3Outcome<RequirementsV3Revision>.Fail(V3Status.Conflict, "STALE_REVISION");
    }
}

internal static class V3StringExtensions
{
    public static string Truncate(this string value, int max) => value.Length <= max ? value : value[..max];
}
