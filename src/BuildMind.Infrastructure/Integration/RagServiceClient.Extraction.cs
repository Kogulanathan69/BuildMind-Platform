using System.Text.Json;
using System.Text.Json.Serialization;
using BuildMind.Application.Abstractions.Regulations;

namespace BuildMind.Infrastructure.Integration;

public sealed partial class RagServiceClient : IRegulationExtractionClient
{
    internal const string ExtractionJobsPath = "internal/v1/regulations/extraction/jobs";
    internal const string ExtractionDocumentsPath = "internal/v1/regulations/documents";

    public async Task<ExtractionDocumentInventory> ListDocumentsAsync(CancellationToken cancellationToken)
    {
        var wire = await GetJsonAsync<WireDocumentInventory>(
                ExtractionDocumentsPath,
                w => w is not null && w.Documents is not null,
                cancellationToken)
            .ConfigureAwait(false);

        var docs = wire.Documents!
            .Where(d => d is not null && !string.IsNullOrWhiteSpace(d.DocumentId) && DocumentIdPattern().IsMatch(d.DocumentId!))
            .Select(d => new ExtractionDocumentSummary(
                d!.DocumentId!,
                d.DocumentName ?? "",
                d.DocumentSha256,
                d.Jurisdiction,
                d.Authority,
                d.Synthetic ?? wire.Synthetic ?? true,
                d.ChunkCount ?? 0))
            .ToArray();

        return new ExtractionDocumentInventory(wire.Synthetic ?? true, docs);
    }

    public async Task<ExtractionJobPackage> StartExtractionAsync(string documentId, int maxCandidates, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(documentId) || !DocumentIdPattern().IsMatch(documentId))
            throw new ArgumentException("DocumentId must be a 64-character lowercase SHA-256 hex digest.", nameof(documentId));
        if (maxCandidates is < 1 or > 2000)
            throw new ArgumentException("MaxCandidates must be between 1 and 2000.", nameof(maxCandidates));

        var wire = await PostJsonAsync<WireExtractionStartRequest, WireExtractionPackage>(
                ExtractionJobsPath,
                new WireExtractionStartRequest(documentId, IncludeTables: true, maxCandidates),
                IsValidExtractionPackage,
                cancellationToken)
            .ConfigureAwait(false);

        return MapExtractionPackage(wire);
    }

    public async Task<ExtractionJobPackage?> GetExtractionJobAsync(string externalJobId, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(externalJobId) || !externalJobId.StartsWith("ext-", StringComparison.Ordinal))
            throw new ArgumentException("Invalid external extraction job id.", nameof(externalJobId));

        var wire = await GetJsonAsync<WireExtractionPackage>(
                $"{ExtractionJobsPath}/{externalJobId}",
                IsValidExtractionPackage,
                cancellationToken)
            .ConfigureAwait(false);

        return MapExtractionPackage(wire);
    }

    internal static bool IsValidExtractionPackage(WireExtractionPackage? pkg)
    {
        if (pkg is null || string.IsNullOrWhiteSpace(pkg.JobId) || pkg.DocumentId is null || !DocumentIdPattern().IsMatch(pkg.DocumentId))
            return false;
        if (pkg.LegalStatusVerified is not false || pkg.Active is not false)
            return false; // NEVER accept auto-verified or active extraction output
        if (pkg.Candidates is null || pkg.ReviewSummary is null)
            return false;
        return pkg.Candidates.All(c =>
            c is not null
            && !string.IsNullOrWhiteSpace(c.RuleId)
            && !string.IsNullOrWhiteSpace(c.Category)
            && !string.IsNullOrWhiteSpace(c.RuleType)
            && c.ReviewStatus is "PENDING" or "NEEDS_CORRECTION"
            && c.LegalStatusVerified is false
            && c.Active is false
            && c.Constraint is not null
            && double.IsFinite(c.Constraint.Value)
            && c.OriginalMeasurement is not null
            && c.Applicability is not null
            && c.Source is not null
            && !string.IsNullOrWhiteSpace(c.Source.OriginalText));
    }

    private static ExtractionJobPackage MapExtractionPackage(WireExtractionPackage wire)
    {
        var candidates = wire.Candidates!.Select(c => new ExtractedRuleCandidate(
            c!.RuleId!,
            c.Category!,
            c.RuleType!,
            c.Description ?? "",
            new ExtractedConstraintSpec(c.Constraint!.Operator!, c.Constraint.Value, c.Constraint.Unit!),
            new ExtractedMeasurement(c.OriginalMeasurement!.Value, c.OriginalMeasurement.Unit!),
            c.Applicability!.JurisdictionId,
            c.Applicability.JurisdictionStatus ?? "UNRESOLVED",
            c.Applicability.Zone,
            c.Applicability.Authority,
            c.Applicability.BuildingType,
            JsonSerializer.Serialize((c.Applicability.Conditions ?? []).Concat(c.Applicability.UnresolvedConditions ?? []).ToArray()),
            JsonSerializer.Serialize(c.Exceptions ?? []),
            JsonSerializer.Serialize(c.ConflictIds ?? []),
            new ExtractedRuleSource(
                c.Source!.DocumentId,
                c.Source.DocumentName ?? "",
                c.Source.DocumentSha256,
                c.Source.PdfPage,
                c.Source.PrintedPage,
                c.Source.Clause,
                c.Source.TableId,
                c.Source.RowHeader,
                c.Source.ColumnHeader,
                c.Source.StartChar,
                c.Source.EndChar,
                c.Source.OriginalText!),
            c.ExtractionMethod ?? "DETERMINISTIC",
            c.Synthetic ?? wire.Synthetic ?? false,
            c.RequiresManualReview ?? true,
            c.Warnings ?? [])).ToArray();

        return new ExtractionJobPackage(
            wire.JobId!,
            wire.DocumentId!,
            wire.DocumentName ?? "",
            wire.Synthetic ?? false,
            wire.ReviewSummary!.PendingReviewCount,
            wire.ReviewSummary.QuarantinedCount,
            wire.ReviewSummary.ConflictCount,
            wire.ReviewSummary.DuplicateCount,
            JsonSerializer.Serialize(new
            {
                wire.ReviewSummary,
                wire.Conflicts,
                wire.Quarantined,
                wire.Warnings,
            }),
            candidates);
    }

    internal sealed record WireExtractionStartRequest(
        [property: JsonPropertyName("documentId")] string DocumentId,
        [property: JsonPropertyName("includeTables")] bool IncludeTables,
        [property: JsonPropertyName("maxCandidates")] int MaxCandidates);

    internal sealed class WireExtractionPackage
    {
        [JsonPropertyName("schemaVersion")] public string? SchemaVersion { get; init; }
        [JsonPropertyName("v0UnreviewedDrafts")] public JsonElement? V0UnreviewedDrafts { get; init; }
        [JsonPropertyName("jobId")] public string? JobId { get; init; }
        [JsonPropertyName("documentId")] public string? DocumentId { get; init; }
        [JsonPropertyName("documentName")] public string? DocumentName { get; init; }
        [JsonPropertyName("synthetic")] public bool? Synthetic { get; init; }
        [JsonPropertyName("legalStatusVerified")] public bool? LegalStatusVerified { get; init; }
        [JsonPropertyName("active")] public bool? Active { get; init; }
        [JsonPropertyName("reviewSummary")] public WireReviewSummary? ReviewSummary { get; init; }
        [JsonPropertyName("candidates")] public List<WireCandidate?>? Candidates { get; init; }
        [JsonPropertyName("quarantined")] public JsonElement? Quarantined { get; init; }
        [JsonPropertyName("conflicts")] public JsonElement? Conflicts { get; init; }
        [JsonPropertyName("warnings")] public List<string>? Warnings { get; init; }
    }

    internal sealed class WireReviewSummary
    {
        [JsonPropertyName("pendingReviewCount")] public int PendingReviewCount { get; init; }
        [JsonPropertyName("quarantinedCount")] public int QuarantinedCount { get; init; }
        [JsonPropertyName("conflictCount")] public int ConflictCount { get; init; }
        [JsonPropertyName("duplicateCount")] public int DuplicateCount { get; init; }
        [JsonPropertyName("v0UnreviewedDraftCount")] public int V0UnreviewedDraftCount { get; init; }
    }

    internal sealed class WireCandidate
    {
        [JsonPropertyName("schemaVersion")] public string? SchemaVersion { get; init; }
        [JsonPropertyName("effectiveFrom")] public string? EffectiveFrom { get; init; }
        [JsonPropertyName("effectiveTo")] public string? EffectiveTo { get; init; }
        [JsonPropertyName("duplicateOf")] public string? DuplicateOf { get; init; }
        [JsonPropertyName("ruleId")] public string? RuleId { get; init; }
        [JsonPropertyName("category")] public string? Category { get; init; }
        [JsonPropertyName("ruleType")] public string? RuleType { get; init; }
        [JsonPropertyName("description")] public string? Description { get; init; }
        [JsonPropertyName("constraint")] public WireConstraintSpec? Constraint { get; init; }
        [JsonPropertyName("originalMeasurement")] public WireMeasurement? OriginalMeasurement { get; init; }
        [JsonPropertyName("applicability")] public WireApplicability? Applicability { get; init; }
        [JsonPropertyName("exceptions")] public JsonElement[]? Exceptions { get; init; }
        [JsonPropertyName("conflictIds")] public string[]? ConflictIds { get; init; }
        [JsonPropertyName("source")] public WireExtractionSource? Source { get; init; }
        [JsonPropertyName("extractionMethod")] public string? ExtractionMethod { get; init; }
        [JsonPropertyName("reviewStatus")] public string? ReviewStatus { get; init; }
        [JsonPropertyName("legalStatusVerified")] public bool? LegalStatusVerified { get; init; }
        [JsonPropertyName("active")] public bool? Active { get; init; }
        [JsonPropertyName("requiresManualReview")] public bool? RequiresManualReview { get; init; }
        [JsonPropertyName("synthetic")] public bool? Synthetic { get; init; }
        [JsonPropertyName("warnings")] public List<string>? Warnings { get; init; }
    }

    internal sealed class WireConstraintSpec
    {
        [JsonPropertyName("operator")] public string? Operator { get; init; }
        [JsonPropertyName("value")] public double Value { get; init; }
        [JsonPropertyName("unit")] public string? Unit { get; init; }
    }

    internal sealed class WireMeasurement
    {
        [JsonPropertyName("value")] public double Value { get; init; }
        [JsonPropertyName("unit")] public string? Unit { get; init; }
    }

    internal sealed class WireApplicability
    {
        [JsonPropertyName("country")] public string? Country { get; init; }
        [JsonPropertyName("district")] public string? District { get; init; }
        [JsonPropertyName("unresolvedConditions")] public JsonElement[]? UnresolvedConditions { get; init; }
        [JsonPropertyName("jurisdictionId")] public string? JurisdictionId { get; init; }
        [JsonPropertyName("jurisdictionStatus")] public string? JurisdictionStatus { get; init; }
        [JsonPropertyName("zone")] public string? Zone { get; init; }
        [JsonPropertyName("authority")] public string? Authority { get; init; }
        [JsonPropertyName("buildingType")] public string? BuildingType { get; init; }
        [JsonPropertyName("conditions")] public JsonElement[]? Conditions { get; init; }
    }

    internal sealed class WireExtractionSource
    {
        [JsonPropertyName("documentId")] public string? DocumentId { get; init; }
        [JsonPropertyName("documentName")] public string? DocumentName { get; init; }
        [JsonPropertyName("documentSha256")] public string? DocumentSha256 { get; init; }
        [JsonPropertyName("pdfPage")] public int? PdfPage { get; init; }
        [JsonPropertyName("printedPage")] public string? PrintedPage { get; init; }
        [JsonPropertyName("clause")] public string? Clause { get; init; }
        [JsonPropertyName("tableId")] public string? TableId { get; init; }
        [JsonPropertyName("rowHeader")] public string? RowHeader { get; init; }
        [JsonPropertyName("columnHeader")] public string? ColumnHeader { get; init; }
        [JsonPropertyName("startChar")] public int? StartChar { get; init; }
        [JsonPropertyName("endChar")] public int? EndChar { get; init; }
        [JsonPropertyName("originalText")] public string? OriginalText { get; init; }
    }

    internal sealed class WireDocumentInventory
    {
        [JsonPropertyName("synthetic")] public bool? Synthetic { get; init; }
        [JsonPropertyName("documents")] public List<WireDocumentItem?>? Documents { get; init; }
    }

    internal sealed class WireDocumentItem
    {
        [JsonPropertyName("documentId")] public string? DocumentId { get; init; }
        [JsonPropertyName("documentName")] public string? DocumentName { get; init; }
        [JsonPropertyName("documentSha256")] public string? DocumentSha256 { get; init; }
        [JsonPropertyName("jurisdiction")] public string? Jurisdiction { get; init; }
        [JsonPropertyName("authority")] public string? Authority { get; init; }
        [JsonPropertyName("synthetic")] public bool? Synthetic { get; init; }
        [JsonPropertyName("chunkCount")] public int? ChunkCount { get; init; }
    }
}
