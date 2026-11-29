using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using BuildMind.Application.Features.Administration;
using BuildMind.Infrastructure.Persistence;
using BuildMind.Infrastructure.Persistence.Records.Administration;
using Microsoft.EntityFrameworkCore;

namespace BuildMind.Infrastructure.CaptainIntegration;

internal sealed class MySqlRegulatoryConstraintReader(BuildMindDbContext context) : IRegulatoryConstraintAdministration
{
    public async Task<IReadOnlyList<RegulatoryConstraintSetView>> ListAsync(CancellationToken token)
    {
        var rows = await context.Set<RegulatoryConstraintSetRecord>()
            .AsNoTracking()
            .OrderBy(r => r.Jurisdiction)
            .ThenBy(r => r.ConstraintKey)
            .Take(200)
            .ToListAsync(token)
            .ConfigureAwait(false);
        return rows.Select(Map).ToArray();
    }

    public async Task<RegulatoryConstraintSetView?> GetAsync(string constraintKey, CancellationToken token)
    {
        var row = await context.Set<RegulatoryConstraintSetRecord>()
            .AsNoTracking()
            .SingleOrDefaultAsync(r => r.ConstraintKey == constraintKey, token)
            .ConfigureAwait(false);
        return row is null ? null : Map(row);
    }

    private static RegulatoryConstraintSetView Map(RegulatoryConstraintSetRecord r)
    {
        using var doc = JsonDocument.Parse(r.DocumentJson);
        return new(r.Id, r.ConstraintKey, r.Jurisdiction, r.RuleSetVersion, r.Status, r.Provenance,
            r.Version, r.ApprovedBy, r.ApprovedAtUtc, r.UpdatedAtUtc, doc.RootElement.Clone());
    }
}

/// <summary>
/// Admin-only applier for <c>REGULATORY_CONSTRAINTS</c> staff proposals (<c>AdminModules.RegulatoryConstraints</c>).
/// Persists reviewed jurisdiction setback tables with explicit provenance; never fabricates council law or claims official approval.
/// </summary>
internal sealed partial class RegulatoryConstraintProposalApplier : IProposalApplier
{
    public string TargetType => "REGULATORY_CONSTRAINTS";
    public string Module => AdminModules.RegulatoryConstraints;

    private static readonly JsonSerializerOptions Strict = new(JsonSerializerDefaults.Web)
    {
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    [GeneratedRegex("^[a-z0-9][a-z0-9._-]{2,127}$")]
    internal static partial Regex KeyPattern();

    public string? Validate(string changeType, string targetKey, string payloadJson)
    {
        if (!KeyPattern().IsMatch(targetKey))
            return "CONSTRAINT_KEY_INVALID";
        if (changeType is "DELETE" or "RETIRE")
            return null;
        if (Encoding.UTF8.GetByteCount(payloadJson) > RegulatoryConstraintSetRecord.DocumentMaxBytes)
            return "CONSTRAINT_PAYLOAD_TOO_LARGE";
        return ParseDocument(payloadJson) is null ? "CONSTRAINT_DOCUMENT_INVALID" : null;
    }

    public async Task<ProposalApplyOutcome> ApplyAsync(BuildMindDbContext context, StaffChangeProposalRecord p, Guid admin,
        DateTimeOffset now, CancellationToken token)
    {
        var existing = await context.Set<RegulatoryConstraintSetRecord>()
            .SingleOrDefaultAsync(r => r.ConstraintKey == p.TargetKey, token)
            .ConfigureAwait(false);

        switch (p.ChangeType)
        {
            case "CREATE":
            {
                if (existing is not null)
                    return ProposalApplyOutcome.Stale;
                var parsed = ParseDocument(p.PayloadJson);
                if (parsed is null)
                    return ProposalApplyOutcome.Invalid;
                context.Add(new RegulatoryConstraintSetRecord
                {
                    Id = Guid.NewGuid(),
                    ConstraintKey = p.TargetKey,
                    Jurisdiction = parsed.Jurisdiction!.Trim(),
                    RuleSetVersion = parsed.RuleSetVersion!.Trim(),
                    Status = "PUBLISHED",
                    DocumentJson = p.PayloadJson,
                    Provenance = parsed.Provenance!.Trim(),
                    Version = 1,
                    ApprovedBy = admin,
                    ApprovedAtUtc = now,
                    UpdatedAtUtc = now,
                });
                break;
            }
            case "UPDATE":
            {
                if (existing is null || existing.Version != p.BaseVersion)
                    return ProposalApplyOutcome.Stale;
                var parsed = ParseDocument(p.PayloadJson);
                if (parsed is null)
                    return ProposalApplyOutcome.Invalid;
                existing.Jurisdiction = parsed.Jurisdiction!.Trim();
                existing.RuleSetVersion = parsed.RuleSetVersion!.Trim();
                existing.Status = "PUBLISHED";
                existing.DocumentJson = p.PayloadJson;
                existing.Provenance = parsed.Provenance!.Trim();
                existing.Version++;
                existing.ApprovedBy = admin;
                existing.ApprovedAtUtc = now;
                existing.UpdatedAtUtc = now;
                break;
            }
            case "DELETE":
            case "RETIRE":
            {
                if (existing is null || existing.Version != p.BaseVersion)
                    return ProposalApplyOutcome.Stale;
                existing.Status = "RETIRED";
                existing.Version++;
                existing.UpdatedAtUtc = now;
                break;
            }
            default:
                return ProposalApplyOutcome.Invalid;
        }

        await context.SaveChangesAsync(token).ConfigureAwait(false);
        return ProposalApplyOutcome.Applied;
    }

    private static ConstraintDocument? ParseDocument(string json)
    {
        try
        {
            var doc = JsonSerializer.Deserialize<ConstraintDocument>(json, Strict);
            if (doc is null
                || string.IsNullOrWhiteSpace(doc.Jurisdiction) || doc.Jurisdiction.Length > 200
                || string.IsNullOrWhiteSpace(doc.RuleSetVersion) || doc.RuleSetVersion.Length > 128
                || string.IsNullOrWhiteSpace(doc.Provenance) || doc.Provenance.Length > 200)
                return null;
            var hasSetback = doc.Setbacks is not null && new[] { doc.Setbacks.FrontM, doc.Setbacks.RearM, doc.Setbacks.SideM, doc.Setbacks.DefaultM }.Any(d => d is not null);
            var hasRules = doc.Rules is { Count: > 0 }
                || doc.MaxPlotCoveragePercent is not null
                || doc.MaxFloorAreaRatio is not null
                || doc.MaxBuildingHeightM is not null
                || doc.MaxFloors is not null
                || doc.MinPlotAreaM2 is not null
                || doc.MinStaircaseWidthM is not null
                || doc.MinParkingSpaces is not null
                || doc.MinRoomAreasM2 is { Count: > 0 }
                || doc.RequireNaturalLightingWindow is true;
            if (!hasSetback && !hasRules)
                return null;
            if (doc.Setbacks is not null)
            {
                var distances = new[] { doc.Setbacks.FrontM, doc.Setbacks.RearM, doc.Setbacks.SideM, doc.Setbacks.DefaultM };
                if (distances.Any(d => d is { } v && (!double.IsFinite(v) || v < 0 || v >= 100)))
                    return null;
            }
            if (doc.MaxPlotCoveragePercent is { } cov && (!double.IsFinite(cov) || cov <= 0 || cov > 100))
                return null;
            if (doc.MaxFloorAreaRatio is { } far && (!double.IsFinite(far) || far <= 0 || far > 100))
                return null;
            if (doc.MaxBuildingHeightM is { } ht && (!double.IsFinite(ht) || ht <= 0 || ht > 1000))
                return null;
            if (doc.AssumedFloorHeightM is { } fh && (!double.IsFinite(fh) || fh <= 1.5 || fh > 10))
                return null;
            if (doc.MaxFloors is { } fl && (fl < 1 || fl > 20))
                return null;
            if (doc.MinPlotAreaM2 is { } minArea && (!double.IsFinite(minArea) || minArea <= 0))
                return null;
            if (doc.MinStaircaseWidthM is { } stairW && (!double.IsFinite(stairW) || stairW <= 0 || stairW > 10))
                return null;
            if (doc.MinParkingSpaces is { } park && (park < 0 || park > 100))
                return null;
            if (doc.MinRoomAreasM2 is { } minRooms && minRooms.Values.Any(v => !double.IsFinite(v) || v <= 0))
                return null;
            return doc;
        }
        catch (Exception e) when (e is JsonException or NotSupportedException or ArgumentException)
        {
            return null;
        }
    }

    private sealed record ConstraintDocument(
        string? Jurisdiction,
        string? RuleSetVersion,
        string? Provenance,
        SetbackDocument? Setbacks = null,
        double? MaxPlotCoveragePercent = null,
        double? MaxFloorAreaRatio = null,
        double? MaxBuildingHeightM = null,
        double? AssumedFloorHeightM = null,
        int? MaxFloors = null,
        double? MinPlotAreaM2 = null,
        double? MinStaircaseWidthM = null,
        int? MinParkingSpaces = null,
        IReadOnlyDictionary<string, double>? MinRoomAreasM2 = null,
        bool? RequireNaturalLightingWindow = null,
        IReadOnlyList<JsonElement>? Rules = null,
        bool Synthetic = false,
        string? Notes = null);

    private sealed record SetbackDocument(double? FrontM, double? RearM, double? SideM, double? DefaultM);
}
