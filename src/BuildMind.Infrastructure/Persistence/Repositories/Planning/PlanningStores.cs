using System.Text.Json;
using BuildMind.Application.Abstractions;
using BuildMind.Infrastructure.CaptainIntegration;
using BuildMind.Application.Features.Generation.Contracts;
using BuildMind.Application.Features.PlanEditor.Contracts;
using BuildMind.Application.Features.PlanEditor.Versioning;
using BuildMind.Application.Features.Planning;
using BuildMind.Domain.ValueObjects;
using BuildMind.Domain.ValueObjects.Land;
using BuildMind.Infrastructure.Persistence.Mapping;
using BuildMind.Infrastructure.Persistence.Records;
using BuildMind.Infrastructure.Persistence.Records.PlanEditor;
using BuildMind.Infrastructure.Persistence.Records.Planning;
using BuildMind.Infrastructure.Persistence.Repositories.Projects;
using BuildMind.Infrastructure.Persistence.Transactions;
using Microsoft.EntityFrameworkCore;

namespace BuildMind.Infrastructure.Persistence.Repositories.Planning;

/// <summary>
/// Shared protected-write helper (ratified A1–A8): every write first locks the project row FOR UPDATE and re-checks
/// owner + authorization version inside the same transaction. Because all protected writers of a project serialize on
/// that row, check-then-insert sequences inside the transaction (idempotency keys, head numbers) are race-free.
/// </summary>
internal sealed class ProtectedPlanningWriter(BuildMindDbContext context, TransactionRunner transactions)
{
    public async Task<ProtectedWriteStatus> RunAsync(Guid projectId, Guid actor, long version,
        Func<CancellationToken, Task<ProtectedWriteStatus>> write, CancellationToken token, long? expectedTokenVersion = null)
    {
        try
        {
            return await transactions.ExecuteAsync(async inner =>
            {
                if (!await new ProjectMutationAuthorization(context).LockAndCheckAsync(projectId, actor, version, inner, expectedTokenVersion).ConfigureAwait(false))
                    throw new Rejected(ProtectedWriteStatus.Denied);
                var status = await write(inner).ConfigureAwait(false);
                if (status != ProtectedWriteStatus.Written)
                    throw new Rejected(status); // roll back anything staged
                return status;
            }, token).ConfigureAwait(false);
        }
        catch (Rejected rejected)
        {
            return rejected.Status;
        }
        finally
        {
            context.ChangeTracker.Clear();
        }
    }

    private sealed class Rejected(ProtectedWriteStatus status) : Exception
    {
        public ProtectedWriteStatus Status { get; } = status;
    }
}

internal static class PlanningJson
{
    public static readonly JsonSerializerOptions Options = new(GenerationContractJson.StrictOptions);
    public static string Write<T>(T value) => JsonSerializer.Serialize(value, Options);
    public static T Read<T>(string json) => JsonSerializer.Deserialize<T>(json, Options)
        ?? throw new InvalidDataException("Stored planning JSON is empty.");
}

internal sealed class MySqlLandRevisionStore(BuildMindDbContext context, TransactionRunner transactions, ICurrentUser? currentUser = null) : ILandRevisionStore
{
    public async Task<LandRevision?> GetCurrentAsync(Guid projectId, CancellationToken token)
    {
        var row = await context.Set<LandRevisionRecord>().AsNoTracking().Where(r => r.ProjectId == projectId)
            .OrderByDescending(r => r.RevisionNumber).FirstOrDefaultAsync(token).ConfigureAwait(false);
        return row is null ? null : ToModel(row);
    }

    public async Task<LandRevision?> GetAsync(Guid projectId, Guid landRevisionId, CancellationToken token)
    {
        var row = await context.Set<LandRevisionRecord>().AsNoTracking()
            .SingleOrDefaultAsync(r => r.ProjectId == projectId && r.Id == landRevisionId, token).ConfigureAwait(false);
        return row is null ? null : ToModel(row);
    }

    public Task<ProtectedWriteStatus> TryAppendAsync(LandRevision revision, Guid? expectedCurrentId, long authorizationVersion,
        CancellationToken token) =>
        new ProtectedPlanningWriter(context, transactions).RunAsync(revision.ProjectId, revision.CreatedBy, authorizationVersion, async inner =>
        {
            var head = await context.Set<LandRevisionRecord>().AsNoTracking().Where(r => r.ProjectId == revision.ProjectId)
                .OrderByDescending(r => r.RevisionNumber).Select(r => new { r.Id, r.RevisionNumber })
                .FirstOrDefaultAsync(inner).ConfigureAwait(false);
            if (head?.Id != expectedCurrentId || revision.RevisionNumber != (head?.RevisionNumber ?? 0) + 1)
                return ProtectedWriteStatus.Conflict;
            var loc = revision.Location is { State: LandLocationState.Provided } l ? l : null;
            var rep = revision.ReportedArea;
            var landJson = PlanningJson.Write(revision.Land);
            var digestHex = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes(landJson))).ToLowerInvariant();
            context.Add(new LandRevisionRecord
            {
                Id = revision.Id, ProjectId = revision.ProjectId, RevisionNumber = revision.RevisionNumber,
                GeometrySchemaVersion = revision.Land.SchemaVersion,
                BoundaryGeometryJson = landJson,
                GeometryHash = $"sha256:{digestHex}",
                LandJson = landJson, AreaM2 = revision.AreaM2, PerimeterM = revision.PerimeterM,
                LocationLocalityId = loc?.LocalityId, LocationLocalityName = loc?.LocalityName,
                LocationLatitude = loc?.Latitude, LocationLongitude = loc?.Longitude,
                LocationSource = loc?.Source?.ToString(),
                LocationVerificationStatus = loc?.VerificationStatus.ToString(),
                LocationVerificationProvider = loc?.VerificationProvider,
                LocationVerifiedAtUtc = loc?.VerifiedAtUtc,
                ReportedAreaOriginalValue = rep?.OriginalValue,
                ReportedAreaUnit = rep?.Unit.ToString(),
                ReportedAreaM2 = rep?.AreaM2,
                ReportedAreaSourceFileId = rep?.Source.FileId,
                ReportedAreaSourcePageNumber = rep?.Source.PageNumber,
                ReportedAreaSourceReferenceText = rep?.Source.ReferenceText,
                ReportedAreaReviewStatus = rep?.ReviewStatus.ToString(),
                MeasurementBasis = revision.MeasurementBasis,
                EdgeCount = revision.EdgeCount,
                SurveyId = revision.SurveyId, CreatedBy = revision.CreatedBy, CreatedAtUtc = revision.CreatedAtUtc,
                FrameJson = revision.FrameJson, GeometryDigest = revision.GeometryDigest,
            });
            await context.SaveChangesAsync(inner).ConfigureAwait(false);
            return ProtectedWriteStatus.Written;
        }, token, currentUser?.TokenVersion);

    private static LandRevision ToModel(LandRevisionRecord row)
    {
        LandLocation? location = null;
        if (row.LocationLocalityName is not null)
        {
            if (!Enum.TryParse<LandLocationSource>(row.LocationSource, out var source)
                || !Enum.TryParse<LandLocationVerificationStatus>(row.LocationVerificationStatus, out var verificationStatus))
            {
                throw new InvalidDataException("Stored land location metadata is invalid.");
            }
            location = LandLocation.Create(row.LocationLocalityName, source, row.LocationLocalityId,
                row.LocationLatitude, row.LocationLongitude, verificationStatus,
                row.LocationVerificationProvider, row.LocationVerifiedAtUtc);
        }

        ReportedLandArea? reportedArea = null;
        if (row.ReportedAreaOriginalValue is { } origValue)
        {
            if (!Enum.TryParse<ReportedAreaUnit>(row.ReportedAreaUnit, out var unit)
                || !Enum.TryParse<ReportedAreaReviewStatus>(row.ReportedAreaReviewStatus, out var reviewStatus)
                || row.ReportedAreaSourceFileId is not { } sourceFileId)
            {
                throw new InvalidDataException("Stored reported land area metadata is invalid.");
            }
            reportedArea = new ReportedLandArea(origValue, unit,
                new LandAreaSourceReference(sourceFileId, row.ReportedAreaSourcePageNumber, row.ReportedAreaSourceReferenceText),
                reviewStatus);
        }

        return new(row.Id, row.ProjectId, row.RevisionNumber,
            PlanningJson.Read<MetricLandDto>(row.LandJson), row.AreaM2, row.EdgeCount, row.SurveyId, row.CreatedBy ?? Guid.Empty, row.CreatedAtUtc,
            row.FrameJson, row.GeometryDigest, row.PerimeterM, location, reportedArea, row.MeasurementBasis);
    }
}

internal sealed class MySqlGenerationJobStore(BuildMindDbContext context, TransactionRunner transactions, ICurrentUser? currentUser = null, M5RuntimeAuthority? m5Authority = null) : IGenerationJobStore
{
    private static readonly JsonSerializerOptions WorkItemJsonOptions = new(JsonSerializerDefaults.Web);
    public bool SupportsDurableQueue => true;

    public Task<ProtectedWriteStatus> TryAuthorizeClaimedAsync(GenerationJob exact, long authorizationVersion, CancellationToken token) =>
        new ProtectedPlanningWriter(context, transactions).RunAsync(exact.ProjectId, exact.RequestedBy, authorizationVersion, async inner =>
        {
            if (m5Authority is not null && !await m5Authority.IsReadyLockedAsync(exact.ProjectId, exact.RequestedBy,
                authorizationVersion, exact.RequirementsRevisionId, exact.LandRevisionId, inner).ConfigureAwait(false))
                return ProtectedWriteStatus.Conflict;
            var matches = await context.Set<GenerationJobRecord>().AsNoTracking().AnyAsync(j => j.Id == exact.Id
                && j.ProjectId == exact.ProjectId && j.RequestedBy == exact.RequestedBy
                && j.RequirementsRevisionId == exact.RequirementsRevisionId && j.LandRevisionId == exact.LandRevisionId
                && j.Status == nameof(GenerationJobStatus.Running), inner).ConfigureAwait(false);
            return matches ? ProtectedWriteStatus.Written : ProtectedWriteStatus.Conflict;
        }, token, currentUser?.TokenVersion);
    public async Task<GenerationJob?> FindByKeyAsync(Guid projectId, Guid actorId, string idempotencyKey, CancellationToken token)
    {
        var row = await context.Set<GenerationJobRecord>().AsNoTracking()
            .SingleOrDefaultAsync(j => j.ProjectId == projectId && j.RequestedBy == actorId && j.IdempotencyKey == idempotencyKey, token)
            .ConfigureAwait(false);
        return row is null ? null : ToModel(row);
    }

    public async Task<GenerationJob?> GetAsync(Guid projectId, Guid jobId, CancellationToken token)
    {
        var row = await context.Set<GenerationJobRecord>().AsNoTracking()
            .SingleOrDefaultAsync(j => j.ProjectId == projectId && j.Id == jobId, token).ConfigureAwait(false);
        return row is null ? null : ToModel(row);
    }

    public async Task<IReadOnlyList<GenerationCandidate>> GetCandidatesAsync(Guid projectId, Guid jobId, CancellationToken token)
    {
        var rows = await context.Set<GenerationCandidateRecord>().AsNoTracking()
            .Where(c => c.ProjectId == projectId && c.JobId == jobId).OrderBy(c => c.Ordinal).ToListAsync(token).ConfigureAwait(false);
        return rows.Select(c =>
        {
            var geometry = JsonSerializer.Deserialize<PlanGeometryDto>(c.GeometryJson, PlanEditorJson.StrictOptions)
                ?? throw new InvalidDataException("Stored candidate geometry is empty.");
            if (PlanRevisionService.ComputeGeometryHash(c.GeometryJson) != c.GeometryHash)
                throw new InvalidDataException("Stored candidate geometry does not match its hash.");
            return new GenerationCandidate(c.Id, c.JobId, c.ProjectId, c.Ordinal, geometry, c.GeometryJson, c.GeometryHash,
                PlanningJson.Read<AlternativeMetricsDto>(c.MetricsJson), PlanningJson.Read<ValidationResultDto>(c.ValidationJson),
                c.DiversitySignature, c.CreatedAtUtc);
        }).ToArray();
    }

    public Task<ProtectedWriteStatus> TryStartAsync(GenerationJob running, long authorizationVersion, CancellationToken token) =>
        new ProtectedPlanningWriter(context, transactions).RunAsync(running.ProjectId, running.RequestedBy, authorizationVersion, async inner =>
        {
            if (m5Authority is not null && !await m5Authority.IsReadyLockedAsync(running.ProjectId, running.RequestedBy, authorizationVersion, running.RequirementsRevisionId, running.LandRevisionId, inner))
                return ProtectedWriteStatus.Conflict;
            if (await context.Set<GenerationJobRecord>().AnyAsync(j => j.ProjectId == running.ProjectId
                    && j.RequestedBy == running.RequestedBy && j.IdempotencyKey == running.IdempotencyKey, inner).ConfigureAwait(false))
                return ProtectedWriteStatus.Conflict;
            context.Add(new GenerationJobRecord
            {
                Id = running.Id, ProjectId = running.ProjectId, RequestedBy = running.RequestedBy,
                IdempotencyKey = running.IdempotencyKey, LandRevisionId = running.LandRevisionId,
                RequirementsRevisionId = running.RequirementsRevisionId, Status = running.Status.ToString(),
                EvidenceMode = running.EvidenceMode, Seed = running.Seed, CreatedAtUtc = running.CreatedAtUtc,
                EvidencePackId = running.EvidencePackId,
                QueuedWorkJson = running.QueuedWorkJson,
                DiagnosticsJson = "[]",
            });
            await context.SaveChangesAsync(inner).ConfigureAwait(false);
            return ProtectedWriteStatus.Written;
        }, token, currentUser?.TokenVersion);

    public Task<ProtectedWriteStatus> TryMarkRunningAsync(Guid projectId, Guid jobId, Guid actorId, long authorizationVersion,
        CancellationToken token) =>
        new ProtectedPlanningWriter(context, transactions).RunAsync(projectId, actorId, authorizationVersion, async inner =>
        {
            var exact = await context.Set<GenerationJobRecord>().AsNoTracking().SingleOrDefaultAsync(j => j.Id == jobId
                && j.ProjectId == projectId && j.RequestedBy == actorId && j.Status == nameof(GenerationJobStatus.Queued), inner).ConfigureAwait(false);
            if (exact is null || (m5Authority is not null && !await m5Authority.IsReadyLockedAsync(projectId, actorId,
                authorizationVersion, exact.RequirementsRevisionId, exact.LandRevisionId, inner).ConfigureAwait(false)))
                return ProtectedWriteStatus.Conflict;
            var updated = await context.Set<GenerationJobRecord>()
                .Where(j => j.Id == jobId && j.ProjectId == projectId && j.RequestedBy == actorId && j.Status == nameof(GenerationJobStatus.Queued))
                .ExecuteUpdateAsync(s => s.SetProperty(j => j.Status, nameof(GenerationJobStatus.Running)), inner)
                .ConfigureAwait(false);
            return updated == 1 ? ProtectedWriteStatus.Written : ProtectedWriteStatus.Conflict;
        }, token, currentUser?.TokenVersion);

    public Task<ProtectedWriteStatus> TryCompleteAsync(GenerationJob completed, IReadOnlyList<GenerationCandidate> candidates,
        long authorizationVersion, CancellationToken token) =>
        new ProtectedPlanningWriter(context, transactions).RunAsync(completed.ProjectId, completed.RequestedBy, authorizationVersion, async inner =>
        {
            if (m5Authority is not null && (completed.Status == GenerationJobStatus.Succeeded || candidates.Count != 0)
                && !await m5Authority.IsReadyLockedAsync(completed.ProjectId, completed.RequestedBy, authorizationVersion,
                    completed.RequirementsRevisionId, completed.LandRevisionId, inner).ConfigureAwait(false))
                return ProtectedWriteStatus.Conflict;
            var diagnostics = PlanningJson.Write(completed.Diagnostics);
            var status = completed.Status.ToString();
            var updated = await context.Set<GenerationJobRecord>()
                .Where(j => j.Id == completed.Id && j.ProjectId == completed.ProjectId && j.RequestedBy == completed.RequestedBy
                    && j.LandRevisionId == completed.LandRevisionId && j.RequirementsRevisionId == completed.RequirementsRevisionId
                    && (j.Status == nameof(GenerationJobStatus.Running) || j.Status == nameof(GenerationJobStatus.Queued)))
                .ExecuteUpdateAsync(s => s
                    .SetProperty(j => j.Status, status)
                    .SetProperty(j => j.Outcome, completed.Outcome)
                    .SetProperty(j => j.ReasonCode, completed.ReasonCode)
                    .SetProperty(j => j.AlgorithmVersion, completed.AlgorithmVersion)
                    .SetProperty(j => j.CompletedAtUtc, completed.CompletedAtUtc)
                    .SetProperty(j => j.DiagnosticsJson, diagnostics), inner).ConfigureAwait(false);
            if (updated != 1)
                return ProtectedWriteStatus.Conflict;
            foreach (var candidate in candidates)
            {
                context.Add(new GenerationCandidateRecord
                {
                    Id = candidate.Id, JobId = candidate.JobId, ProjectId = candidate.ProjectId, Ordinal = candidate.Ordinal,
                    GeometryJson = candidate.GeometryJson, GeometryHash = candidate.GeometryHash,
                    MetricsJson = PlanningJson.Write(candidate.Metrics), ValidationJson = PlanningJson.Write(candidate.Validation),
                    DiversitySignature = candidate.DiversitySignature, CreatedAtUtc = candidate.CreatedAtUtc,
                });
            }
            await context.SaveChangesAsync(inner).ConfigureAwait(false);
            return ProtectedWriteStatus.Written;
        }, token, currentUser?.TokenVersion);

    public async Task<GenerationWorkItem?> ClaimNextQueuedAsync(string workerInstanceId, DateTimeOffset claimedAtUtc, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(workerInstanceId))
            throw new ArgumentException("Worker instance identifier is required.", nameof(workerInstanceId));

        return await transactions.ExecuteAsync<GenerationWorkItem?>(async inner =>
        {
            var ids = await context.Database.SqlQuery<Guid>($"""
                SELECT id AS Value
                FROM generation_jobs
                WHERE status = 'Queued' AND queued_work_json IS NOT NULL
                ORDER BY created_at_utc ASC
                LIMIT 1
                FOR UPDATE SKIP LOCKED
                """).ToListAsync(inner).ConfigureAwait(false);
            if (ids.Count == 0)
                return null;

            var jobId = ids[0];
            var row = await context.Set<GenerationJobRecord>().AsNoTracking()
                .SingleOrDefaultAsync(j => j.Id == jobId, inner).ConfigureAwait(false);
            if (row is null || row.Status != nameof(GenerationJobStatus.Queued) || string.IsNullOrWhiteSpace(row.QueuedWorkJson))
                return null;

            var updated = await context.Set<GenerationJobRecord>()
                .Where(j => j.Id == jobId && j.Status == nameof(GenerationJobStatus.Queued))
                .ExecuteUpdateAsync(s => s
                    .SetProperty(j => j.Status, nameof(GenerationJobStatus.Running))
                    .SetProperty(j => j.ClaimedByInstance, workerInstanceId)
                    .SetProperty(j => j.ClaimedAtUtc, claimedAtUtc), inner)
                .ConfigureAwait(false);
            if (updated != 1)
                return null;

            return JsonSerializer.Deserialize<GenerationWorkItem>(row.QueuedWorkJson, WorkItemJsonOptions)
                ?? throw new InvalidDataException("Stored generation work item JSON is empty.");
        }, token).ConfigureAwait(false);
    }

    public Task<int> RecoverStaleRunningJobsAsync(string reasonCode, DateTimeOffset staleBeforeUtc, DateTimeOffset completedAtUtc, CancellationToken token) =>
        context.Set<GenerationJobRecord>()
            .Where(j => j.Status == nameof(GenerationJobStatus.Running)
                && ((j.ClaimedAtUtc != null && j.ClaimedAtUtc < staleBeforeUtc)
                    || (j.ClaimedAtUtc == null && j.CreatedAtUtc < staleBeforeUtc)))
            .ExecuteUpdateAsync(s => s
                .SetProperty(j => j.Status, nameof(GenerationJobStatus.Failed))
                .SetProperty(j => j.Outcome, GenerationOutcomes.Unavailable)
                .SetProperty(j => j.ReasonCode, reasonCode)
                .SetProperty(j => j.CompletedAtUtc, completedAtUtc), token);

    // System terminal CAS, not a customer-authorized write. No client endpoint and no candidate/plan mutation.
    public async Task<bool> TryAbandonAsync(GenerationJob exact, DateTimeOffset completedAtUtc, CancellationToken token)
    {
        if (exact.Status is not (GenerationJobStatus.Queued or GenerationJobStatus.Running)) return false;
        var expected = exact.Status.ToString();
        return await context.Set<GenerationJobRecord>().Where(j => j.Id == exact.Id && j.ProjectId == exact.ProjectId
            && j.RequestedBy == exact.RequestedBy && j.RequirementsRevisionId == exact.RequirementsRevisionId
            && j.LandRevisionId == exact.LandRevisionId && j.Status == expected)
            .ExecuteUpdateAsync(s => s.SetProperty(j => j.Status, nameof(GenerationJobStatus.Failed))
                .SetProperty(j => j.Outcome, GenerationOutcomes.Unavailable)
                .SetProperty(j => j.ReasonCode, "GENERATION_AUTHORITY_OR_QUEUE_LOST")
                .SetProperty(j => j.CompletedAtUtc, completedAtUtc), token).ConfigureAwait(false) == 1;
    }

    public Task<int> MarkInterruptedJobsFailedAsync(string reasonCode, DateTimeOffset completedAtUtc, CancellationToken token) =>
        context.Set<GenerationJobRecord>()
            .Where(j => j.Status == nameof(GenerationJobStatus.Running))
            .ExecuteUpdateAsync(s => s
                .SetProperty(j => j.Status, nameof(GenerationJobStatus.Failed))
                .SetProperty(j => j.Outcome, GenerationOutcomes.Unavailable)
                .SetProperty(j => j.ReasonCode, reasonCode)
                .SetProperty(j => j.CompletedAtUtc, completedAtUtc), token);

    private static GenerationJob ToModel(GenerationJobRecord row) => new(row.Id, row.ProjectId, row.RequestedBy, row.IdempotencyKey,
        row.LandRevisionId, row.RequirementsRevisionId, Enum.Parse<GenerationJobStatus>(row.Status), row.Outcome, row.ReasonCode,
        row.AlgorithmVersion, row.EvidenceMode, row.Seed, row.CreatedAtUtc, row.CompletedAtUtc,
        PlanningJson.Read<DiagnosticDto[]>(row.DiagnosticsJson), row.EvidencePackId);
}

internal sealed class MySqlPlanCreationStore(BuildMindDbContext context, TransactionRunner transactions, ICurrentUser? currentUser = null, M5RuntimeAuthority? m5Authority = null) : IPlanCreationStore
{
    public Task<ProtectedWriteStatus> TryCreateAsync(PlanRevisionSnapshot firstRevision, IssuedValidationEvidence evidence,
        long authorizationVersion, CancellationToken token)
    {
        if (firstRevision.VersionNumber != 1 || firstRevision.ParentRevisionId is not null
            || evidence.Reference.ValidationId != firstRevision.Validation.ValidationId
            || evidence.Reference.GeometryHash != firstRevision.GeometryHash || evidence.Reference.HasBlockingIssues)
            throw new ArgumentException("A first revision must be version 1 citing matching nonblocking server evidence.");
        return new ProtectedPlanningWriter(context, transactions).RunAsync(firstRevision.ProjectId, firstRevision.CreatedBy,
            authorizationVersion, async inner =>
            {
                if (m5Authority is not null && !await m5Authority.IsReadyLockedAsync(firstRevision.ProjectId, firstRevision.CreatedBy, authorizationVersion, firstRevision.RequirementsRevisionId, firstRevision.LandRevisionId, inner))
                    return ProtectedWriteStatus.Conflict;
                if (await context.Set<PlanRecord>().AnyAsync(p => p.ProjectId == firstRevision.ProjectId
                        && p.PlanId == firstRevision.PlanId, inner).ConfigureAwait(false))
                    return ProtectedWriteStatus.Conflict;
                context.Add(new PlanRecord { ProjectId = firstRevision.ProjectId, PlanId = firstRevision.PlanId });
                await context.SaveChangesAsync(inner).ConfigureAwait(false);
                context.Add(PlanValidationLedger.ToRecord(evidence));
                context.Add(PlanRevisionMapper.ToRecord(firstRevision));
                await context.SaveChangesAsync(inner).ConfigureAwait(false);
                await context.Set<PlanRecord>()
                    .Where(p => p.ProjectId == firstRevision.ProjectId && p.PlanId == firstRevision.PlanId && p.HeadRevisionId == null)
                    .ExecuteUpdateAsync(s => s.SetProperty(p => p.HeadRevisionId, firstRevision.RevisionId), inner).ConfigureAwait(false);
                return ProtectedWriteStatus.Written;
            }, token, currentUser?.TokenVersion);
    }
}

internal static class PlanValidationLedger
{
    public static PlanValidationEvidenceRecord ToRecord(IssuedValidationEvidence evidence) => new()
    {
        ValidationId = evidence.Reference.ValidationId, ProjectId = evidence.ProjectId, PlanId = evidence.PlanId,
        ValidatorVersion = evidence.Reference.ValidatorVersion, GeometryHash = evidence.Reference.GeometryHash,
        GeometryValid = evidence.Reference.GeometryValid, RequirementsMatch = evidence.Reference.RequirementsMatch,
        RegulatoryEvidenceStatus = evidence.Reference.RegulatoryEvidenceStatus, HasBlockingIssues = evidence.Reference.HasBlockingIssues,
        ValidatedAtUtc = evidence.Reference.ValidatedAtUtc, DiagnosticsJson = PlanningJson.Write(evidence.Diagnostics),
    };
}
