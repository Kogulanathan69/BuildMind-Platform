using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BuildMind.Application.Features.Generation.Contracts;
using BuildMind.Application.Features.PlanEditor.Contracts;
using BuildMind.Application.Features.PlanEditor.Versioning;
using BuildMind.Application.Features.Requirements.Abstractions;
using BuildMind.Application.Features.V3;
using BuildMind.Domain.Entities;

namespace BuildMind.Application.Features.Planning;

/// <summary>
/// Fingerprints of the planning inputs that are not themselves revisions: reviewed boundary roles, site context,
/// published rules and design preferences. A run stores the stamp it was made with; a different stamp today means the
/// layouts are outdated. The land and requirement revision ids are compared separately.
/// </summary>
public sealed record PlanningInputStamp(string Roles, string Site, string Rules, string Preferences)
{
    public static PlanningInputStamp Of(V3GenerationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var (site, regulation) = (context.Site, context.Regulation);
        return new(
            Hash(string.Join(',', site.EdgeRoles)),
            // North changes no geometry, and local grids were once stamped as 0: unknown and 0 are the same input.
            Hash(JsonSerializer.Serialize(new { NorthBearingDeg = site.NorthBearingDeg ?? 0.0, site.BoundaryProvenance, site.RoadCentrelines, site.Exclusions, context.Design })
                // Surveyed gate sides steer where the access is placed. Added only when present, so stamps made
                // before gates were recorded (and sites with none) keep their value and are not outdated.
                + (site.GateEdges is { Count: > 0 } gates ? "|gates:" + string.Join(',', gates.Order()) : string.Empty)),
            // The evaluation date is deliberately left out: its effect on the rules shows in the envelope check.
            Hash(string.Join('\n', new[] { regulation.JurisdictionId, regulation.Zone, regulation.BuildingUse, regulation.BuildingType, regulation.RoadClass }
                .Concat(regulation.Rules.Select(r => r.GetRawText()).Order(StringComparer.Ordinal)))),
            Hash(context.Requirements?.GetRawText() ?? string.Empty));
    }

    public IReadOnlyList<string> Differences(PlanningInputStamp now)
    {
        ArgumentNullException.ThrowIfNull(now);
        var changed = new List<string>();
        if (Roles != now.Roles) changed.Add(PlanCurrencyReasons.BoundaryRoles);
        if (Site != now.Site) changed.Add(PlanCurrencyReasons.SiteContext);
        if (Rules != now.Rules) changed.Add(PlanCurrencyReasons.Rules);
        if (Preferences != now.Preferences) changed.Add(PlanCurrencyReasons.Preferences);
        return changed;
    }

    private static string Hash(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
}

public static class PlanCurrencyReasons
{
    public const string Land = "LAND_CHANGED";
    public const string Requirements = "REQUIREMENTS_CHANGED";
    public const string BoundaryRoles = "BOUNDARY_ROLES_CHANGED";
    public const string SiteContext = "SITE_CONTEXT_CHANGED";
    public const string Rules = "RULES_CHANGED";
    public const string Preferences = "PREFERENCES_CHANGED";
    public const string OutsideEnvelope = "OUTSIDE_CURRENT_ENVELOPE";
    public const string EnvelopeNotEstablished = "ENVELOPE_NOT_ESTABLISHED";
}

/// <summary>Whether a run or a saved plan still matches today's authoritative inputs. History is never altered.</summary>
public sealed record PlanCurrency(bool Current, IReadOnlyList<string> Reasons)
{
    public const string StaleCode = "STALE_PLANNING_INPUTS";

    public static PlanCurrency From(IReadOnlyCollection<string> reasons) => new(reasons.Count == 0, reasons.Distinct().ToArray());
}

/// <summary>The input stamp stored with a generation run (null for runs made before stamps were kept).</summary>
public interface IPlanningInputStampStore
{
    Task<PlanningInputStamp?> ForJobAsync(Guid projectId, Guid jobId, CancellationToken token);

    Task<PlanningInputStamp?> ForPlanAsync(Guid projectId, Guid planId, CancellationToken token);
}

public sealed class PlanCurrencyService(
    ILandRevisionStore lands, IRequirementRevisionRepository requirements, IGenerationPolicyProvider policies,
    IPlanningComputeClient compute, IApplicableRegulatoryConstraintResolver resolver, IPlanRevisionStore revisions,
    IGenerationJobStore jobs, IPlanningInputStampStore stamps, IV3GenerationContextProvider? v3Context = null,
    IV3PlanRevisionStore? v3Revisions = null)
{
    private static readonly HashSet<string> EnvelopeFindings = new(StringComparer.Ordinal)
    {
        "ROOM_OUTSIDE_PARCEL", "ROOM_OUTSIDE_BUILDABLE_AREA", "SETBACKS_INVALID", "PLOT_COVERAGE_EXCEEDED",
        "FLOOR_AREA_RATIO_EXCEEDED", "FLOOR_COUNT_EXCEEDED", "BUILDING_HEIGHT_EXCEEDED", "MIN_PLOT_AREA_NOT_MET",
    };

    /// <summary>A finished generation run: revisions, stored inputs, then every alternative against today's envelope.</summary>
    public async Task<PlanCurrency?> ForJobAsync(Guid projectId, Guid jobId, CancellationToken token)
    {
        var job = await jobs.GetAsync(projectId, jobId, token).ConfigureAwait(false);
        if (job is null) return null;
        var (land, requirement, reasons) = await RevisionsAsync(projectId, job.LandRevisionId, job.RequirementsRevisionId, token).ConfigureAwait(false);
        if (land is null || requirement is null || reasons.Count > 0) return PlanCurrency.From(reasons);
        await AddStampDifferencesAsync(reasons, await stamps.ForJobAsync(projectId, jobId, token).ConfigureAwait(false), land, token).ConfigureAwait(false);
        foreach (var candidate in await jobs.GetCandidatesAsync(projectId, jobId, token).ConfigureAwait(false))
            await AddEnvelopeFindingAsync(reasons, land, requirement, candidate.Geometry, token).ConfigureAwait(false);
        return PlanCurrency.From(reasons);
    }

    /// <summary>A saved plan (its latest saved geometry). Null when the plan does not exist.</summary>
    public async Task<PlanCurrency?> ForPlanAsync(Guid ownerId, Guid projectId, Guid planId, CancellationToken token)
    {
        var head = await revisions.GetCurrentAsync(projectId, planId, token).ConfigureAwait(false);
        if (head is null) return null;
        var (land, requirement, reasons) = await RevisionsAsync(projectId, head.LandRevisionId, head.RequirementsRevisionId, token).ConfigureAwait(false);
        if (land is null || requirement is null || reasons.Count > 0) return PlanCurrency.From(reasons);
        await AddStampDifferencesAsync(reasons, await stamps.ForPlanAsync(projectId, planId, token).ConfigureAwait(false), land, token).ConfigureAwait(false);
        var geometry = JsonSerializer.Deserialize<PlanGeometryDto>(head.GeometryJson, PlanEditorJson.StrictOptions)
            ?? throw new InvalidDataException("Stored plan geometry is empty.");
        await AddEnvelopeFindingAsync(reasons, land, requirement, geometry, token).ConfigureAwait(false);
        // The studio keeps its own edited document; it must still sit inside the envelope too.
        if (v3Revisions is not null
            && await v3Revisions.GetLatestAsync(ownerId, projectId, planId, token).ConfigureAwait(false) is { } edited)
            await AddEnvelopeFindingAsync(reasons, land, requirement, RoomsOnly(edited.GeometryJson, geometry), token).ConfigureAwait(false);
        return PlanCurrency.From(reasons);
    }

    private async Task<(LandRevision? Land, RequirementRevision? Requirement, List<string> Reasons)> RevisionsAsync(
        Guid projectId, Guid landRevisionId, Guid requirementsRevisionId, CancellationToken token)
    {
        var land = await lands.GetCurrentAsync(projectId, token).ConfigureAwait(false);
        var requirement = await requirements.GetCurrentAsync(projectId, token).ConfigureAwait(false);
        var reasons = new List<string>();
        if (land?.Id != landRevisionId) reasons.Add(PlanCurrencyReasons.Land);
        if (requirement?.Id != requirementsRevisionId) reasons.Add(PlanCurrencyReasons.Requirements);
        return (land, requirement, reasons);
    }

    private async Task AddStampDifferencesAsync(List<string> reasons, PlanningInputStamp? made, LandRevision land, CancellationToken token)
    {
        if (made is null || v3Context is null) return;
        if (await v3Context.GetAsync(EnvelopeProbe(land, 1), token).ConfigureAwait(false) is { } now)
            reasons.AddRange(made.Differences(PlanningInputStamp.Of(now)));
    }

    private async Task AddEnvelopeFindingAsync(List<string> reasons, LandRevision land, RequirementRevision requirement,
        PlanGeometryDto geometry, CancellationToken token)
    {
        var resolved = await resolver.ResolveAsync(land.ProjectId, land, policies.Get(), token, requirement.Content.FloorCount).ConfigureAwait(false);
        if (resolved.Constraints?.UnresolvedCategories?.Contains(PlanCurrencyReasons.EnvelopeNotEstablished) == true)
        {
            reasons.Add(PlanCurrencyReasons.EnvelopeNotEstablished);
            return;
        }
        var json = JsonSerializer.Serialize(geometry, PlanEditorJson.StrictOptions);
        var check = await compute.ValidatePlanAsync(new PlanCheckRequest(land.ProjectId, land.Id, land.Land,
            resolved.MappedEdgeSetbacksM, null, geometry, json, PlanRevisionService.ComputeGeometryHash(json), resolved.Constraints),
            token).ConfigureAwait(false);
        if (check.Diagnostics.Any(d => EnvelopeFindings.Contains(d.Code)))
            reasons.Add(PlanCurrencyReasons.OutsideEnvelope);
        else if (check.Diagnostics.Any(d => d.Code is "PLAN_SCHEMA_INVALID" or "LAND_INVALID" or "COORDINATE_FRAME_MISMATCH"))
            reasons.Add(PlanCurrencyReasons.EnvelopeNotEstablished); // a check that could not run never counts as a pass
    }

    /// <summary>The smallest input that identifies a land for the context and envelope reads.</summary>
    public static GenerationInputDto EnvelopeProbe(LandRevision land, int floorCount)
    {
        ArgumentNullException.ThrowIfNull(land);
        return new()
        {
            SchemaVersion = GenerationSchemas.Input, ProjectId = land.ProjectId, LandRevisionId = land.Id,
            RequirementsRevisionId = land.Id, Land = land.Land,
            RoomProgram = new RoomProgramDto { Level = 0, CatalogueVersion = GenerationSchemas.RoomCatalogue, EffectiveFloorCount = floorCount, Rooms = [] },
            AdjacencyPreferences = [],
            RegulatoryEvidence = new RegulatoryEvidenceDto { Status = RegulatoryEvidenceStatuses.Missing, RuleSetVersion = null, Constraints = [], Gaps = [] },
            Seed = 1,
        };
    }

    /// <summary>The rooms and circulation of a bm-geometry/3.x document, for an envelope-only check.</summary>
    private static PlanGeometryDto RoomsOnly(string v3GeometryJson, PlanGeometryDto frame)
    {
        using var document = JsonDocument.Parse(v3GeometryJson);
        var floors = document.RootElement.GetProperty("floors").EnumerateArray().Select(floor =>
        {
            // The check's schema needs each room to name its walls; the room outline itself supplies them.
            var walls = new List<WallDto>();
            var rooms = floor.GetProperty("spaces").EnumerateArray().Select(space =>
            {
                var ring = space.GetProperty("polygon").EnumerateArray()
                    .Select(p => new CoordinatePointDto { X = p.GetProperty("x").GetDouble(), Y = p.GetProperty("y").GetDouble() }).ToList();
                if (ring.Count > 0 && (ring[0].X != ring[^1].X || ring[0].Y != ring[^1].Y)) ring.Add(ring[0]);
                var own = Enumerable.Range(0, Math.Max(0, ring.Count - 1))
                    .Select(i => new WallDto { Id = Guid.NewGuid(), Start = ring[i], End = ring[i + 1], Thickness = 0.1 }).ToArray();
                walls.AddRange(own);
                return new RoomDto
                {
                    Id = Guid.NewGuid(), Name = space.GetProperty("name").GetString() ?? "Room",
                    Type = space.GetProperty("type").GetString() ?? "room", Polygon = ring, WallIds = own.Select(w => w.Id).ToArray(),
                };
            }).ToArray();
            return new FloorDto
            {
                Id = Guid.NewGuid(), Level = floor.GetProperty("level").GetInt32(), Rooms = rooms, Walls = walls, Openings = [],
            };
        }).ToArray();
        return new PlanGeometryDto
        {
            SchemaVersion = frame.SchemaVersion, ProjectId = frame.ProjectId, PlanId = frame.PlanId,
            LandRevisionId = frame.LandRevisionId, RequirementsRevisionId = frame.RequirementsRevisionId,
            CoordinateSystem = frame.CoordinateSystem, Floors = floors,
        };
    }
}
