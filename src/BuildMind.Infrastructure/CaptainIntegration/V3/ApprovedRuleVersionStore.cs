using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using BuildMind.Infrastructure.Persistence;
using BuildMind.Infrastructure.Persistence.Records.RegulationV3;
using Microsoft.EntityFrameworkCore;

namespace BuildMind.Infrastructure.CaptainIntegration.V3;

/// <summary>Configuration <c>BuildMind:V3</c>. Defaults keep V2 generation and the STEP 8B / G06 hold.</summary>
public sealed class V3Options
{
    public const string Section = "BuildMind:V3";

    /// <summary><c>v2</c> (default, rollback) or <c>v3</c>.</summary>
    public string GenerationEngine { get; init; } = "v2";

    /// <summary>Jurisdiction id used for applicability. Null = unresolved (V3 then returns NEEDS_REVIEW truthfully).</summary>
    public string? JurisdictionId { get; init; }

    /// <summary>
    /// STEP 8B / G06 hold. Real (non-synthetic) rules cannot be stored or published while false, and the Python service
    /// refuses them regardless. Changing this requires Team Captain authorisation and human review.
    /// </summary>
    public bool RealRuleActivationAuthorised { get; init; }

    public bool UseV3 => string.Equals(GenerationEngine, "v3", StringComparison.OrdinalIgnoreCase);
}

public enum RuleVersionWriteStatus { Written, Duplicate, Invalid, RealRuleActivationOnHold, NotFound, Conflict, SamePersonReview }

/// <summary>Administration view of one stored rule version and its audited publication history.</summary>
public sealed record RuleVersionSummary(Guid Id, string RuleId, int Version, string Category, string PayloadSha256, bool Synthetic,
    string Publication, DateOnly EffectiveFrom, DateOnly? EffectiveTo, string DeclaredReviewerId, DateOnly DeclaredReviewedOn, Guid CreatedBy,
    DateTime CreatedAtUtc, IReadOnlyList<RulePublicationEvent> Events);

public sealed record RulePublicationEvent(string Action, Guid Actor, DateTime AtUtc, string? Note);

/// <summary>
/// Approved bm-rule/3.0 versions: immutable payloads, audited publication. Structural validation of a payload is
/// done by the Python V3 contract on use; this store checks identity fields, the review record and the hold.
/// </summary>
public sealed class ApprovedRuleVersionStore
{
    private static readonly HashSet<string> Categories = new(StringComparer.Ordinal)
    {
        "SETBACK_FRONT", "SETBACK_REAR", "SETBACK_SIDE", "ROAD_RESERVATION", "PLOT_COVERAGE_MAX", "FLOOR_AREA_RATIO_MAX",
        "BUILDING_HEIGHT_MAX", "FLOOR_COUNT_MAX", "MIN_PLOT_AREA", "MIN_ROOM_AREA", "MIN_ROOM_WIDTH", "MIN_STAIR_WIDTH",
        "MIN_PARKING_SPACES",
    };

    private readonly BuildMindDbContext _context;
    private readonly V3Options _options;
    private readonly TimeProvider _time;

    internal ApprovedRuleVersionStore(BuildMindDbContext context, V3Options options, TimeProvider time)
    {
        _context = context;
        _options = options;
        _time = time;
    }

    public async Task<(RuleVersionWriteStatus Status, Guid? Id)> RegisterAsync(string payloadJson, Guid actor, CancellationToken token)
    {
        JsonElement root;
        try
        {
            using var document = JsonDocument.Parse(payloadJson);
            root = document.RootElement.Clone();
        }
        catch (JsonException)
        {
            return (RuleVersionWriteStatus.Invalid, null);
        }
        if (!TryRead(root, out var ruleId, out var version, out var category, out var synthetic, out var from, out var to,
                out var reviewer, out var reviewedOn))
            return (RuleVersionWriteStatus.Invalid, null);
        if (!synthetic && !_options.RealRuleActivationAuthorised) return (RuleVersionWriteStatus.RealRuleActivationOnHold, null);
        if (await _context.Set<RegulationRuleVersionRecord>().AnyAsync(r => r.RuleId == ruleId && r.Version == version, token)
                .ConfigureAwait(false))
            return (RuleVersionWriteStatus.Duplicate, null);
        var id = Guid.NewGuid();
        _context.Add(new RegulationRuleVersionRecord
        {
            Id = id, RuleId = ruleId, Version = version, Category = category, PayloadJson = payloadJson,
            PayloadSha256 = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(payloadJson))),
            Synthetic = synthetic, Publication = "UNPUBLISHED", EffectiveFrom = from, EffectiveTo = to, ReviewerId = reviewer,
            ReviewedOn = reviewedOn, CreatedBy = actor, CreatedAtUtc = Micro(_time.GetUtcNow()), RowVersion = 1,
        });
        await _context.SaveChangesAsync(token).ConfigureAwait(false);
        return (RuleVersionWriteStatus.Written, id);
    }

    public async Task<RuleVersionWriteStatus> SetPublicationAsync(Guid id, bool publish, Guid actor, string? note, CancellationToken token)
    {
        var record = await _context.Set<RegulationRuleVersionRecord>().FirstOrDefaultAsync(r => r.Id == id, token).ConfigureAwait(false);
        if (record is null) return RuleVersionWriteStatus.NotFound;
        if (publish && !record.Synthetic && !_options.RealRuleActivationAuthorised) return RuleVersionWriteStatus.RealRuleActivationOnHold;
        // Human review: the administrator who registered a version cannot also publish it (two-person rule).
        if (publish && record.CreatedBy == actor) return RuleVersionWriteStatus.SamePersonReview;
        var target = publish ? "PUBLISHED" : "UNPUBLISHED";
        if (record.Publication == target) return RuleVersionWriteStatus.Conflict;
        record.Publication = target;
        record.RowVersion++;
        _context.Add(new RegulationRulePublicationEventRecord
        {
            Id = Guid.NewGuid(), RuleVersionId = id, Action = publish ? "PUBLISH" : "UNPUBLISH", Actor = actor,
            AtUtc = Micro(_time.GetUtcNow()), Note = string.IsNullOrWhiteSpace(note) ? null : note.Trim()[..Math.Min(note.Trim().Length, 500)],
        });
        try
        {
            await _context.SaveChangesAsync(token).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            return RuleVersionWriteStatus.Conflict;
        }
        return RuleVersionWriteStatus.Written;
    }

    public async Task<IReadOnlyList<RuleVersionSummary>> ListAsync(CancellationToken token)
    {
        var rows = await _context.Set<RegulationRuleVersionRecord>().AsNoTracking()
            .OrderBy(r => r.RuleId).ThenBy(r => r.Version).Take(500).ToListAsync(token).ConfigureAwait(false);
        var ids = rows.Select(r => r.Id).ToList();
        var events = (await _context.Set<RegulationRulePublicationEventRecord>().AsNoTracking()
                .Where(e => ids.Contains(e.RuleVersionId)).OrderBy(e => e.AtUtc).ToListAsync(token).ConfigureAwait(false))
            .GroupBy(e => e.RuleVersionId).ToDictionary(g => g.Key, g => g.Select(e => new RulePublicationEvent(e.Action, e.Actor, e.AtUtc, e.Note)).ToList());
        return rows.Select(r => new RuleVersionSummary(r.Id, r.RuleId, r.Version, r.Category, r.PayloadSha256, r.Synthetic, r.Publication,
            r.EffectiveFrom, r.EffectiveTo, r.ReviewerId, r.ReviewedOn, r.CreatedBy, r.CreatedAtUtc,
            events.GetValueOrDefault(r.Id) ?? [])).ToList();
    }

    /// <summary>
    /// Published payloads for the V3 engine, with <c>publication</c> set from the audited store state. Real rules are
    /// excluded while the hold is in force (defence in depth; Python also refuses them).
    /// </summary>
    public async Task<IReadOnlyList<JsonElement>> PublishedPayloadsAsync(CancellationToken token)
    {
        var rows = await _context.Set<RegulationRuleVersionRecord>().AsNoTracking()
            .Where(r => r.Publication == "PUBLISHED" && (r.Synthetic || _options.RealRuleActivationAuthorised))
            .OrderBy(r => r.RuleId).ThenBy(r => r.Version)
            .Select(r => r.PayloadJson).ToListAsync(token).ConfigureAwait(false);
        var output = new List<JsonElement>(rows.Count);
        foreach (var json in rows)
        {
            var node = JsonNode.Parse(json)!.AsObject();
            node["publication"] = "PUBLISHED";
            output.Add(JsonSerializer.SerializeToElement(node));
        }
        return output;
    }

    /// <summary>
    /// Identifies the published rule set a result was computed against: the ordered rule ids and versions, hashed.
    /// Two results carrying the same version were produced from exactly the same rules; publishing or unpublishing
    /// one rule changes it. "none" when nothing is published, so an answer can never imply rules that do not exist.
    /// </summary>
    public async Task<string> PublishedSetVersionAsync(CancellationToken token)
    {
        var rows = await _context.Set<RegulationRuleVersionRecord>().AsNoTracking()
            .Where(r => r.Publication == "PUBLISHED" && (r.Synthetic || _options.RealRuleActivationAuthorised))
            .OrderBy(r => r.RuleId).ThenBy(r => r.Version)
            .Select(r => new { r.RuleId, r.Version }).ToListAsync(token).ConfigureAwait(false);
        if (rows.Count == 0)
            return "none";
        var text = string.Join("\n", rows.Select(r => $"{r.RuleId}@{r.Version}"));
        return "ruleset:" + V3Hashing.Sha256Hex(text)[..16];
    }

    internal static bool TryRead(JsonElement root, out string ruleId, out int version, out string category, out bool synthetic,
        out DateOnly from, out DateOnly? to, out string reviewer, out DateOnly reviewedOn)
    {
        ruleId = category = reviewer = string.Empty;
        version = 0;
        synthetic = false;
        from = reviewedOn = default;
        to = null;
        try
        {
            if (root.GetProperty("schemaVersion").GetString() != "bm-rule/3.0") return false;
            ruleId = root.GetProperty("ruleId").GetString() ?? string.Empty;
            version = root.GetProperty("version").GetInt32();
            category = root.GetProperty("category").GetString() ?? string.Empty;
            synthetic = root.GetProperty("synthetic").GetBoolean();
            from = DateOnly.Parse(root.GetProperty("effectiveFrom").GetString()!, System.Globalization.CultureInfo.InvariantCulture);
            to = root.TryGetProperty("effectiveTo", out var t) && t.ValueKind == JsonValueKind.String
                ? DateOnly.Parse(t.GetString()!, System.Globalization.CultureInfo.InvariantCulture) : null;
            var review = root.GetProperty("review");
            if (review.GetProperty("status").GetString() != "APPROVED") return false;
            reviewer = review.GetProperty("reviewerId").GetString() ?? string.Empty;
            reviewedOn = DateOnly.Parse(review.GetProperty("reviewedOn").GetString()!, System.Globalization.CultureInfo.InvariantCulture);
            return ruleId.Length is >= 3 and <= 100 && version >= 1 && Categories.Contains(category) && reviewer.Length is > 0 and <= 120;
        }
        catch (Exception e) when (e is KeyNotFoundException or InvalidOperationException or FormatException)
        {
            return false;
        }
    }

    private static DateTime Micro(DateTimeOffset value) =>
        new(value.UtcDateTime.Ticks - (value.UtcDateTime.Ticks % 10), DateTimeKind.Utc);
}
