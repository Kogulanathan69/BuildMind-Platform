using System.Text.Json;
using BuildMind.Application.Features.Generation.Contracts;
using BuildMind.Application.Features.PlanEditor.Contracts;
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

    /// <summary>Ring positions of the sides the customer's survey evidence shows a gate on (matched by endpoints, like roles).</summary>
    private static IReadOnlyList<int> GateEdgesOf(IReadOnlyList<CoordinatePointDto> exterior, IReadOnlyList<LandEdge> edges,
        IEnumerable<BuildMind.Infrastructure.Persistence.Records.Planning.LandEdgeRoleRecord> reviews)
    {
        var gateIds = LandEdgeRoleService.GateEdgeIdsOf(reviews).ToHashSet();
        if (gateIds.Count == 0) return [];
        var marked = edges.Where(e => gateIds.Contains(e.EdgeId)).Select(e => e with { Role = "ROAD_FRONTAGE" }).ToList();
        var roles = SiteContextV3Mapper.EdgeRoles(exterior, marked);
        return [.. roles.Select((r, i) => (r, i)).Where(x => x.r == "FRONT").Select(x => x.i)];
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

        var frameRead = SiteContextV3Mapper.ReadFrame(land?.FrameJson, reviews.ToDictionary(r => r.EdgeId, r => r.Role));
        var crs = frameRead.Crs;
        var edges = frameRead.Edges;

        var site = new SiteContextV3Dto(
            // What the customer confirmed for this revision wins; a georeferenced frame is the only other source.
            LandEdgeRoleService.NorthOf(reviews) ?? SiteContextV3Mapper.GridNorthBearing(crs),
            "USER_ESTIMATED",
            SiteContextV3Mapper.EdgeRoles(input.Land.Boundary.Exterior, edges),
            [],
            [],
            GateEdgesOf(input.Land.Boundary.Exterior, edges, reviews));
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
