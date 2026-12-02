using System.Text.Json;
using BuildMind.Application.Features.PlanEditor.Contracts;
using BuildMind.Application.Features.Planning;

namespace BuildMind.Application.Features.Generation.Contracts;

/// <summary>
/// V3 site context sent with <c>captain-generation-run/3</c> (python-services/app/internal/generation_v3.py).
/// <para>
/// <see cref="NorthBearingDeg"/> is the bearing of north measured clockwise from the plan +Y axis. A land frame built from
/// a projected CRS has axes grid-east/grid-north, so grid north is 0°; grid convergence is not applied and the drawings
/// say "grid north". Without a CRS frame north is unknown (<c>null</c>), never assumed.
/// </para>
/// </summary>
public sealed record SiteContextV3Dto(
    double? NorthBearingDeg,
    string BoundaryProvenance,
    IReadOnlyList<string> EdgeRoles,
    IReadOnlyList<IReadOnlyList<CoordinatePointDto>> RoadCentrelines,
    IReadOnlyList<ExclusionV3Dto> Exclusions);

public sealed record ExclusionV3Dto(string Kind, IReadOnlyList<CoordinatePointDto> Polygon, string Provenance, string Label);

/// <summary>
/// Regulation context. <see cref="Rules"/> are opaque approved <c>bm-rule/3.0</c> payloads (validated by Python).
/// Real-rule activation cannot be requested: the wire flag is always false while STEP 8B / G06 is on hold.
/// </summary>
public sealed record RegulationContextV3Dto(
    string? JurisdictionId,
    DateOnly OnDate,
    string? Zone,
    string? BuildingUse,
    string? BuildingType,
    string? RoadClass,
    IReadOnlyList<JsonElement> Rules);

/// <summary>Design inputs (not legal values). Null = not supplied.</summary>
public sealed record DesignInputsV3Dto(double? FloorToFloorM, double? PlinthM, double? ParapetM);

/// <summary>Pure mapping from reviewed land edge roles to the V3 per-edge role list.</summary>
public static class SiteContextV3Mapper
{
    public const double MatchToleranceM = 1e-6;

    public static readonly IReadOnlyDictionary<string, string> RoleMap = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["ROAD_FRONTAGE"] = "FRONT",
        ["SIDE"] = "SIDE",
        ["REAR"] = "REAR",
        ["UNASSIGNED"] = "UNKNOWN",
    };

    /// <summary>
    /// Role for every exterior edge of <paramref name="exterior"/> (closed or open ring, in generation order).
    /// Edges are matched by endpoints in either direction; an edge with no reviewed match is UNKNOWN (never inferred).
    /// </summary>
    public static IReadOnlyList<string> EdgeRoles(IReadOnlyList<CoordinatePointDto> exterior, IReadOnlyList<LandEdge> reviewedEdges)
    {
        ArgumentNullException.ThrowIfNull(exterior);
        ArgumentNullException.ThrowIfNull(reviewedEdges);
        var ring = exterior.Count > 1 && Same(exterior[0], exterior[^1]) ? exterior.Take(exterior.Count - 1).ToArray() : exterior.ToArray();
        var roles = new List<string>(ring.Length);
        for (var i = 0; i < ring.Length; i++)
        {
            var a = ring[i];
            var b = ring[(i + 1) % ring.Length];
            var match = reviewedEdges.FirstOrDefault(e => Matches(e, a, b));
            roles.Add(match is not null && RoleMap.TryGetValue(match.Role, out var role) ? role : "UNKNOWN");
        }
        return roles;
    }

    public static double? GridNorthBearing(string? frameCrs) => string.IsNullOrWhiteSpace(frameCrs) ? null : 0.0;

    private static bool Matches(LandEdge edge, CoordinatePointDto a, CoordinatePointDto b) =>
        edge.Start.Length == 2 && edge.End.Length == 2
        && ((Near(edge.Start, a) && Near(edge.End, b)) || (Near(edge.Start, b) && Near(edge.End, a)));

    private static bool Near(double[] p, CoordinatePointDto q) =>
        Math.Abs(p[0] - q.X) <= MatchToleranceM && Math.Abs(p[1] - q.Y) <= MatchToleranceM;

    private static bool Same(CoordinatePointDto p, CoordinatePointDto q) => p.X == q.X && p.Y == q.Y;
}
