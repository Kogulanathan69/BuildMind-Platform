using System.Text.Json;
using BuildMind.Application.Features.Generation.Contracts;
using BuildMind.Application.Features.Planning;
using BuildMind.Infrastructure.Persistence;
using BuildMind.Infrastructure.Persistence.Records;
using Microsoft.EntityFrameworkCore;

namespace BuildMind.Infrastructure.CaptainIntegration.V3;

/// <summary>
/// Builds the V3 context from persisted, reviewed data only: the generation's land revision frame (CRS, edges),
/// customer-reviewed edge roles, and published approved rules. Nothing is inferred: missing roles become UNKNOWN,
/// a missing CRS means north is unknown, an unconfigured jurisdiction is unresolved. The boundary provenance is
/// reported as USER_ESTIMATED until survey verification is persisted (never overstated).
/// </summary>
public sealed class V3GenerationContextProvider : IV3GenerationContextProvider
{
    private readonly BuildMindDbContext _context;
    private readonly ApprovedRuleVersionStore _rules;
    private readonly V3Options _options;
    private readonly TimeProvider _time;

    internal V3GenerationContextProvider(BuildMindDbContext context, ApprovedRuleVersionStore rules, V3Options options, TimeProvider time)
    {
        _context = context;
        _rules = rules;
        _options = options;
        _time = time;
    }

    public async Task<V3GenerationContext?> GetAsync(GenerationInputDto input, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (!_options.UseV3) return null;

        var land = await _context.Set<LandRevisionRecord>().AsNoTracking()
            .Where(l => l.Id == input.LandRevisionId && l.ProjectId == input.ProjectId)
            .Select(l => new { l.Id, l.FrameJson }).FirstOrDefaultAsync(token).ConfigureAwait(false);
        var reviews = await _context.Set<BuildMind.Infrastructure.Persistence.Records.Planning.LandEdgeRoleRecord>().AsNoTracking()
            .Where(r => r.LandRevisionId == input.LandRevisionId && r.ProjectId == input.ProjectId)
            .ToListAsync(token).ConfigureAwait(false);

        string? crs = null;
        var edges = new List<LandEdge>();
        if (land?.FrameJson is { } frame)
        {
            using var document = JsonDocument.Parse(frame);
            var root = document.RootElement;
            if (root.TryGetProperty("frame", out var f) && f.TryGetProperty("crs", out var c) && c.ValueKind == JsonValueKind.String)
                crs = c.GetString();
            if (root.TryGetProperty("edges", out var list) && list.ValueKind == JsonValueKind.Array)
            {
                var roles = reviews.ToDictionary(r => r.EdgeId, r => r.Role);
                foreach (var e in list.EnumerateArray())
                {
                    static double[] P(JsonElement v) => v.EnumerateArray().Select(x => x.GetDouble()).ToArray();
                    var id = e.GetProperty("edgeId").GetGuid();
                    edges.Add(new LandEdge(id, P(e.GetProperty("start")), P(e.GetProperty("end")), e.GetProperty("lengthM").GetDouble(),
                        e.GetProperty("gridBearingDeg").GetDouble(), roles.GetValueOrDefault(id, "UNASSIGNED"), null));
                }
            }
        }

        var site = new SiteContextV3Dto(
            SiteContextV3Mapper.GridNorthBearing(crs),
            "USER_ESTIMATED",
            SiteContextV3Mapper.EdgeRoles(input.Land.Boundary.Exterior, edges),
            [],
            []);
        var regulation = new RegulationContextV3Dto(
            _options.JurisdictionId, DateOnly.FromDateTime(_time.GetUtcNow().UtcDateTime), null, "RESIDENTIAL", null, null,
            await _rules.PublishedPayloadsAsync(token).ConfigureAwait(false));
        // WP01: the latest stored bm-requirements/3.0 revision of the project steers V3 generation (none = programme only).
        var requirements = await _context.Set<BuildMind.Infrastructure.Persistence.Records.PlanV3.RequirementsRevisionV3Record>()
            .AsNoTracking().Where(r => r.ProjectId == input.ProjectId).OrderByDescending(r => r.Revision)
            .Select(r => r.PayloadJson).FirstOrDefaultAsync(token).ConfigureAwait(false);
        JsonElement? requirementsPayload = requirements is null ? null : JsonDocument.Parse(requirements).RootElement.Clone();
        return new V3GenerationContext(site, regulation, new DesignInputsV3Dto(null, null, null), requirementsPayload);
    }
}
