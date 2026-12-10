using System.Text.Json;
using BuildMind.Application.Abstractions.Errors;
using BuildMind.Application.Abstractions.Regulations;
using BuildMind.Application.Features.Administration;
using BuildMind.Infrastructure.Persistence;
using BuildMind.Infrastructure.Persistence.Records.Administration;
using BuildMind.Infrastructure.Persistence.Transactions;
using Microsoft.EntityFrameworkCore;

namespace BuildMind.Infrastructure.CaptainIntegration;

internal sealed class RegulationRuleCandidateStore(
    BuildMindDbContext context,
    TransactionRunner transactions,
    IRegulationExtractionClient extractionClient,
    IAdministrationStore administration,
    TimeProvider time) : IRegulationRuleCandidateAdministration
{
    private DateTimeOffset Now() => new MicrosecondTimeProvider(time).GetUtcNow();

    public async Task<RegulationReviewResult<(ExtractionJobView Job, IReadOnlyList<RuleCandidateView> Candidates)>> StartExtractionAsync(
        Guid actorId, string documentId, int maxCandidates, CancellationToken token)
    {
        ExtractionJobPackage package;
        try
        {
            package = await extractionClient.StartExtractionAsync(documentId, maxCandidates, token).ConfigureAwait(false);
        }
        catch (DependencyFailureException)
        {
            return new(RegulationReviewStatus.Unavailable, Code: "REGULATION_PROVIDER_UNAVAILABLE");
        }
        catch (ArgumentException)
        {
            return new(RegulationReviewStatus.ValidationFailed, Code: "REGULATION_SOURCE_UNVERIFIED");
        }

        return await transactions.ExecuteAsync(async inner =>
        {
            var existingJob = await context.Set<RegulationExtractionJobRecord>()
                .AsNoTracking()
                .SingleOrDefaultAsync(j => j.ExternalJobId == package.ExternalJobId, inner)
                .ConfigureAwait(false);
            if (existingJob is not null)
            {
                var existingCandidates = await context.Set<RegulationRuleCandidateRecord>()
                    .AsNoTracking()
                    .Where(c => c.JobId == existingJob.Id)
                    .OrderBy(c => c.RuleKey)
                    .ToListAsync(inner)
                    .ConfigureAwait(false);
                return RegulationReviewResult<(ExtractionJobView, IReadOnlyList<RuleCandidateView>)>.Ok(
                    (MapJob(existingJob), existingCandidates.Select(MapCandidate).ToArray()));
            }

            var now = Now();
            var job = new RegulationExtractionJobRecord
            {
                Id = Guid.NewGuid(),
                ExternalJobId = package.ExternalJobId,
                DocumentId = package.DocumentId,
                DocumentName = package.DocumentName,
                Synthetic = package.Synthetic,
                CandidateCount = package.Candidates.Count,
                QuarantinedCount = package.QuarantinedCount,
                ConflictCount = package.ConflictCount,
                DuplicateCount = package.DuplicateCount,
                SummaryJson = package.SummaryJson,
                RequestedBy = actorId,
                CreatedAtUtc = now,
            };
            context.Add(job);

            var records = package.Candidates.Select(c => new RegulationRuleCandidateRecord
            {
                Id = Guid.NewGuid(),
                JobId = job.Id,
                RuleKey = c.RuleId,
                Category = c.Category,
                RuleType = c.RuleType,
                Description = c.Description,
                Comparator = c.Constraint.Operator,
                NormalizedValue = c.Constraint.Value,
                NormalizedUnit = c.Constraint.Unit,
                OriginalValue = c.OriginalMeasurement.Value,
                OriginalUnit = c.OriginalMeasurement.Unit,
                JurisdictionId = c.JurisdictionId,
                JurisdictionStatus = c.JurisdictionStatus,
                Zone = c.Zone,
                ConditionsJson = c.ConditionsJson,
                ExceptionsJson = c.ExceptionsJson,
                ConflictIdsJson = c.ConflictIdsJson,
                SourceDocumentId = c.Source.DocumentId ?? package.DocumentId,
                SourceDocumentName = c.Source.DocumentName,
                SourcePdfPage = c.Source.PdfPage,
                SourceClause = c.Source.Clause,
                SourceStartChar = c.Source.StartChar,
                SourceEndChar = c.Source.EndChar,
                SourceExcerpt = c.Source.OriginalText,
                ExtractionMethod = c.ExtractionMethod,
                ReviewStatus = "PENDING_REVIEW",
                LegalStatusVerified = false,
                Active = false,
                Version = 1,
                RowVersion = 1,
                UpdatedAtUtc = now,
            }).ToArray();

            context.AddRange(records);
            await context.SaveChangesAsync(inner).ConfigureAwait(false);
            await AdminAudit.AppendAsync(context, actorId, "REGULATION_EXTRACTION_RECORDED", "REGULATION_EXTRACTION_JOB",
                job.Id.ToString("D"), null, new { job.ExternalJobId, job.DocumentId, job.CandidateCount, job.Synthetic }, now, inner)
                .ConfigureAwait(false);
            return RegulationReviewResult<(ExtractionJobView, IReadOnlyList<RuleCandidateView>)>.Ok(
                (MapJob(job), records.Select(MapCandidate).ToArray()));
        }, token).ConfigureAwait(false);
    }

    public async Task<ExtractionJobView?> GetExtractionJobAsync(Guid jobId, CancellationToken token)
    {
        var row = await context.Set<RegulationExtractionJobRecord>().AsNoTracking()
            .SingleOrDefaultAsync(j => j.Id == jobId, token).ConfigureAwait(false);
        return row is null ? null : MapJob(row);
    }

    public async Task<IReadOnlyList<ExtractionJobView>> ListExtractionJobsAsync(int page, int pageSize, CancellationToken token)
    {
        var rows = await context.Set<RegulationExtractionJobRecord>().AsNoTracking()
            .OrderByDescending(j => j.CreatedAtUtc)
            .ThenBy(j => j.ExternalJobId)
            .Skip((Math.Max(1, page) - 1) * Math.Clamp(pageSize, 1, 100))
            .Take(Math.Clamp(pageSize, 1, 100))
            .ToListAsync(token)
            .ConfigureAwait(false);
        return rows.Select(MapJob).ToArray();
    }

    public async Task<IReadOnlyList<RuleCandidateView>> ListJobCandidatesAsync(Guid jobId, CancellationToken token)
    {
        var rows = await context.Set<RegulationRuleCandidateRecord>().AsNoTracking()
            .Where(c => c.JobId == jobId)
            .OrderBy(c => c.RuleKey)
            .ToListAsync(token)
            .ConfigureAwait(false);
        return rows.Select(MapCandidate).ToArray();
    }

    public async Task<RegulationReviewResult<(ExtractionJobView Job, IReadOnlyList<RuleCandidateView> Candidates)>> RetryExtractionJobAsync(
        Guid actorId, Guid jobId, int maxCandidates, CancellationToken token)
    {
        var existing = await context.Set<RegulationExtractionJobRecord>().AsNoTracking()
            .SingleOrDefaultAsync(j => j.Id == jobId, token).ConfigureAwait(false);
        if (existing is null)
            return new(RegulationReviewStatus.NotFound, Code: "NOT_FOUND");
        return await StartExtractionAsync(actorId, existing.DocumentId, maxCandidates, token).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<RuleCandidateView>> ListCandidatesAsync(
        string? reviewStatus, string? jurisdiction, string? category, int page, int pageSize, CancellationToken token)
    {
        var q = context.Set<RegulationRuleCandidateRecord>().AsNoTracking();
        if (!string.IsNullOrWhiteSpace(reviewStatus))
            q = q.Where(c => c.ReviewStatus == reviewStatus.Trim());
        if (!string.IsNullOrWhiteSpace(jurisdiction))
            q = q.Where(c => c.JurisdictionId == jurisdiction.Trim());
        if (!string.IsNullOrWhiteSpace(category))
            q = q.Where(c => c.Category == category.Trim());

        var rows = await q.OrderByDescending(c => c.UpdatedAtUtc)
            .ThenBy(c => c.RuleKey)
            .Skip((Math.Max(1, page) - 1) * Math.Clamp(pageSize, 1, 100))
            .Take(Math.Clamp(pageSize, 1, 100))
            .ToListAsync(token)
            .ConfigureAwait(false);
        return rows.Select(MapCandidate).ToArray();
    }

    public async Task<RuleCandidateView?> GetCandidateAsync(Guid candidateId, CancellationToken token)
    {
        var row = await context.Set<RegulationRuleCandidateRecord>().AsNoTracking()
            .SingleOrDefaultAsync(c => c.Id == candidateId, token).ConfigureAwait(false);
        return row is null ? null : MapCandidate(row);
    }

    public Task<RegulationReviewResult<RuleCandidateView>> CorrectCandidateAsync(
        Guid actorId, Guid candidateId, CorrectRuleCandidateCommand cmd, CancellationToken token) =>
        transactions.ExecuteAsync(async inner =>
        {
            var row = await context.Set<RegulationRuleCandidateRecord>()
                .SingleOrDefaultAsync(c => c.Id == candidateId, inner).ConfigureAwait(false);
            if (row is null)
                return new RegulationReviewResult<RuleCandidateView>(RegulationReviewStatus.NotFound, Code: "NOT_FOUND");
            if (row.RowVersion != cmd.ExpectedRowVersion)
                return new RegulationReviewResult<RuleCandidateView>(RegulationReviewStatus.Conflict, Code: "ROW_VERSION_CONFLICT");
            if (row.ReviewStatus == "PUBLISHED")
                return new RegulationReviewResult<RuleCandidateView>(RegulationReviewStatus.Conflict, Code: "CANDIDATE_ALREADY_PUBLISHED");

            if (cmd.NormalizedValue is { } nv && (!double.IsFinite(nv) || nv < 0))
                return new RegulationReviewResult<RuleCandidateView>(RegulationReviewStatus.ValidationFailed, Code: "REGULATION_RULE_INCOMPLETE");

            if (!string.IsNullOrWhiteSpace(cmd.Comparator))
                row.Comparator = cmd.Comparator.Trim();
            if (cmd.NormalizedValue is { } v)
                row.NormalizedValue = v;
            if (!string.IsNullOrWhiteSpace(cmd.NormalizedUnit))
                row.NormalizedUnit = cmd.NormalizedUnit.Trim();
            if (cmd.JurisdictionId is not null)
            {
                row.JurisdictionId = string.IsNullOrWhiteSpace(cmd.JurisdictionId) ? null : cmd.JurisdictionId.Trim();
                row.JurisdictionStatus = row.JurisdictionId is null ? "UNRESOLVED" : "DOCUMENT_SUPPORTED";
            }
            if (cmd.Zone is not null)
                row.Zone = string.IsNullOrWhiteSpace(cmd.Zone) ? null : cmd.Zone.Trim();
            if (!string.IsNullOrWhiteSpace(cmd.ConditionsJson))
                row.ConditionsJson = cmd.ConditionsJson;
            if (!string.IsNullOrWhiteSpace(cmd.ExceptionsJson))
                row.ExceptionsJson = cmd.ExceptionsJson;

            var now = Now();
            // Any modification invalidates prior expert verification and keeps the rule inactive.
            row.ReviewStatus = "NEEDS_CORRECTION";
            row.LegalStatusVerified = false;
            row.Active = false;
            row.ReviewedBy = actorId;
            row.ReviewedAtUtc = now;
            row.ReviewNote = cmd.ReviewNote?.Trim();
            row.Version++;
            row.RowVersion++;
            row.UpdatedAtUtc = now;

            await context.SaveChangesAsync(inner).ConfigureAwait(false);
            await AdminAudit.AppendAsync(context, actorId, "REGULATION_CANDIDATE_CORRECTED", "REGULATION_RULE_CANDIDATE",
                row.Id.ToString("D"), cmd.ReviewNote?.Trim(), new { row.Version, row.RuleKey }, now, inner).ConfigureAwait(false);
            return RegulationReviewResult<RuleCandidateView>.Ok(MapCandidate(row));
        }, token);

    public Task<RegulationReviewResult<RuleCandidateView>> VerifyCandidateAsync(
        Guid actorId, Guid candidateId, long expectedRowVersion, string reviewReference, string? note, CancellationToken token) =>
        transactions.ExecuteAsync(async inner =>
        {
            if (string.IsNullOrWhiteSpace(reviewReference) || reviewReference.Trim().Length > 64)
                return new RegulationReviewResult<RuleCandidateView>(RegulationReviewStatus.ValidationFailed, Code: "REVIEW_REFERENCE_REQUIRED");

            var row = await context.Set<RegulationRuleCandidateRecord>()
                .SingleOrDefaultAsync(c => c.Id == candidateId, inner).ConfigureAwait(false);
            if (row is null)
                return new RegulationReviewResult<RuleCandidateView>(RegulationReviewStatus.NotFound, Code: "NOT_FOUND");
            if (row.RowVersion != expectedRowVersion)
                return new RegulationReviewResult<RuleCandidateView>(RegulationReviewStatus.Conflict, Code: "ROW_VERSION_CONFLICT");
            if (row.ReviewStatus == "REJECTED" || row.ReviewStatus == "PUBLISHED")
                return new RegulationReviewResult<RuleCandidateView>(RegulationReviewStatus.Conflict, Code: "INVALID_CANDIDATE_STATE");
            if (string.IsNullOrWhiteSpace(row.JurisdictionId) || row.JurisdictionStatus != "DOCUMENT_SUPPORTED")
                return new RegulationReviewResult<RuleCandidateView>(RegulationReviewStatus.ValidationFailed, Code: "REGULATION_JURISDICTION_UNRESOLVED");
            var conflicts = JsonSerializer.Deserialize<string[]>(row.ConflictIdsJson) ?? [];
            if (conflicts.Length > 0)
                return new RegulationReviewResult<RuleCandidateView>(RegulationReviewStatus.Conflict, Code: "REGULATION_CONFLICT_UNRESOLVED");

            var now = Now();
            row.ReviewStatus = "EXPERT_VERIFIED";
            row.ReviewedBy = actorId;
            row.ReviewedAtUtc = now;
            row.ReviewReference = reviewReference.Trim();
            row.ReviewNote = note?.Trim();
            row.RowVersion++;
            row.UpdatedAtUtc = now;

            await context.SaveChangesAsync(inner).ConfigureAwait(false);
            await AdminAudit.AppendAsync(context, actorId, "REGULATION_CANDIDATE_VERIFIED", "REGULATION_RULE_CANDIDATE",
                row.Id.ToString("D"), note?.Trim(), new { row.RuleKey, row.ReviewReference, row.JurisdictionId }, now, inner).ConfigureAwait(false);
            return RegulationReviewResult<RuleCandidateView>.Ok(MapCandidate(row));
        }, token);

    public Task<RegulationReviewResult<RuleCandidateView>> RejectCandidateAsync(
        Guid actorId, Guid candidateId, long expectedRowVersion, string reason, CancellationToken token) =>
        transactions.ExecuteAsync(async inner =>
        {
            if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length > 500)
                return new RegulationReviewResult<RuleCandidateView>(RegulationReviewStatus.ValidationFailed, Code: "REASON_REQUIRED");

            var row = await context.Set<RegulationRuleCandidateRecord>()
                .SingleOrDefaultAsync(c => c.Id == candidateId, inner).ConfigureAwait(false);
            if (row is null)
                return new RegulationReviewResult<RuleCandidateView>(RegulationReviewStatus.NotFound, Code: "NOT_FOUND");
            if (row.RowVersion != expectedRowVersion)
                return new RegulationReviewResult<RuleCandidateView>(RegulationReviewStatus.Conflict, Code: "ROW_VERSION_CONFLICT");

            var now = Now();
            row.ReviewStatus = "REJECTED";
            row.LegalStatusVerified = false;
            row.Active = false;
            row.ReviewedBy = actorId;
            row.ReviewedAtUtc = now;
            row.ReviewNote = reason.Trim();
            row.RowVersion++;
            row.UpdatedAtUtc = now;

            await context.SaveChangesAsync(inner).ConfigureAwait(false);
            await AdminAudit.AppendAsync(context, actorId, "REGULATION_CANDIDATE_REJECTED", "REGULATION_RULE_CANDIDATE",
                row.Id.ToString("D"), reason.Trim(), new { row.RuleKey }, now, inner).ConfigureAwait(false);
            return RegulationReviewResult<RuleCandidateView>.Ok(MapCandidate(row));
        }, token);

    public async Task<RegulationReviewResult<Guid>> SubmitPublicationProposalAsync(
        Guid actorId, Guid candidateId, string constraintKey, string ruleSetVersion, string? note, CancellationToken token)
    {
        var candidate = await context.Set<RegulationRuleCandidateRecord>().AsNoTracking()
            .SingleOrDefaultAsync(c => c.Id == candidateId, token).ConfigureAwait(false);
        if (candidate is null)
            return new(RegulationReviewStatus.NotFound, Code: "NOT_FOUND");
        if (candidate.ReviewStatus != "EXPERT_VERIFIED")
            return new(RegulationReviewStatus.ValidationFailed, Code: "REGULATION_REVIEW_REQUIRED");
        var job = await context.Set<RegulationExtractionJobRecord>().AsNoTracking()
            .SingleAsync(j => j.Id == candidate.JobId, token).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(candidate.JurisdictionId) || candidate.JurisdictionStatus != "DOCUMENT_SUPPORTED")
            return new(RegulationReviewStatus.ValidationFailed, Code: "REGULATION_JURISDICTION_UNRESOLVED");

        var docPayload = BuildProposalDocument(candidate, ruleSetVersion, job.Synthetic, note);
        var submit = await administration.SubmitProposalAsync(
            actorId,
            AdminModules.RegulatoryConstraints,
            new SubmitProposalCommand("REGULATORY_CONSTRAINTS", constraintKey, "CREATE", null, docPayload),
            token).ConfigureAwait(false);

        return submit.Status switch
        {
            AdminStatus.Success => RegulationReviewResult<Guid>.Ok(submit.Value!.ProposalId),
            AdminStatus.Conflict => new(RegulationReviewStatus.Conflict, Code: submit.Code),
            AdminStatus.ValidationFailed => new(RegulationReviewStatus.ValidationFailed, Code: submit.Code),
            _ => new(RegulationReviewStatus.NotFound, Code: submit.Code),
        };
    }

    private static string BuildProposalDocument(RegulationRuleCandidateRecord c, string ruleSetVersion, bool synthetic, string? notes)
    {
        double? front = c.RuleType == "FRONT_SETBACK" ? c.NormalizedValue : null;
        double? rear = c.RuleType == "REAR_SETBACK" ? c.NormalizedValue : null;
        double? side = c.RuleType == "SIDE_SETBACK" ? c.NormalizedValue : null;
        double? maxCov = c.RuleType == "MAX_PLOT_COVERAGE" ? c.NormalizedValue : null;
        double? maxFar = c.RuleType == "FLOOR_AREA_RATIO" ? c.NormalizedValue : null;
        double? maxHt = c.RuleType == "MAX_BUILDING_HEIGHT" ? c.NormalizedValue : null;
        int? maxFloors = c.RuleType == "PERMITTED_FLOORS" ? (int)Math.Floor(c.NormalizedValue) : null;

        return JsonSerializer.Serialize(new
        {
            jurisdiction = c.JurisdictionId,
            ruleSetVersion,
            provenance = $"{c.SourceDocumentName} (p.{c.SourcePdfPage}, ref:{c.ReviewReference})",
            setbacks = front is not null || rear is not null || side is not null ? new { frontM = front, rearM = rear, sideM = side } : null,
            maxPlotCoveragePercent = maxCov,
            maxFloorAreaRatio = maxFar,
            maxBuildingHeightM = maxHt,
            maxFloors,
            rules = new[]
            {
                new
                {
                    ruleKey = c.RuleKey,
                    category = c.Category,
                    ruleType = c.RuleType,
                    comparator = c.Comparator,
                    value = c.NormalizedValue,
                    unit = c.NormalizedUnit,
                    sourceDocumentId = c.SourceDocumentId,
                    sourcePdfPage = c.SourcePdfPage,
                    reviewReference = c.ReviewReference,
                },
            },
            synthetic,
            notes,
        });
    }

    private static ExtractionJobView MapJob(RegulationExtractionJobRecord r) => new(
        r.Id, r.ExternalJobId, r.DocumentId, r.DocumentName, r.Synthetic,
        r.CandidateCount, r.QuarantinedCount, r.ConflictCount, r.DuplicateCount, r.RequestedBy, r.CreatedAtUtc);

    private static RuleCandidateView MapCandidate(RegulationRuleCandidateRecord c) => new(
        c.Id, c.JobId, c.RuleKey, c.Category, c.RuleType, c.Description, c.Comparator,
        c.NormalizedValue, c.NormalizedUnit, c.OriginalValue, c.OriginalUnit,
        c.JurisdictionId, c.JurisdictionStatus, c.Zone, c.ConditionsJson, c.ExceptionsJson, c.ConflictIdsJson,
        c.SourceDocumentId, c.SourceDocumentName, c.SourcePdfPage, c.SourceClause, c.SourceStartChar, c.SourceEndChar,
        c.SourceExcerpt, c.ExtractionMethod, c.ReviewStatus, c.LegalStatusVerified, c.Active,
        c.Version, c.RowVersion, c.ReviewedBy, c.ReviewedAtUtc, c.ReviewReference, c.ReviewNote, c.UpdatedAtUtc);
}
