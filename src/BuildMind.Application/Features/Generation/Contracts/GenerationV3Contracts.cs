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
    IReadOnlyList<ExclusionV3Dto> Exclusions,
    // Boundary sides (ring positions) on which a survey shows a gate: evidence for access planning, never legal access.
    IReadOnlyList<int>? GateEdges = null);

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
    /// Edges are matched by endpoints in either direction; an edge with no reviewed match, or with reviewed matches that disagree, is UNKNOWN (never inferred).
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
            var distinct = reviewedEdges.Where(e => Matches(e, a, b))
                .Select(e => RoleMap.TryGetValue(e.Role, out var role) ? role : "UNKNOWN").Distinct().ToArray();
            roles.Add(distinct.Length == 1 ? distinct[0] : "UNKNOWN"); // none, or reviewed edges that disagree: not inferred
        }
        return roles;
    }

    /// <summary>
    /// One setback distance per boundary-ring edge (the order <c>ParcelEdgeIndex</c> uses), taken from the customer-reviewed role of the
    /// geometrically matching edge. Reviewed edges are stored in calculation-frame order, so position is never used. Returns null when any
    /// ring edge has no unambiguous role or no published value (the role value, else <paramref name="fallback"/>): nothing is invented.
    /// </summary>
    public static double[]? RingOrderedSetbacks(IReadOnlyList<CoordinatePointDto> exterior, IReadOnlyList<LandEdge> reviewedEdges,
        double? front, double? rear, double? side, double? fallback)
    {
        var roles = EdgeRoles(exterior, reviewedEdges);
        if (roles.Count == 0) return null;
        var result = new double[roles.Count];
        for (var i = 0; i < roles.Count; i++)
        {
            var value = roles[i] switch { "FRONT" => front ?? fallback, "REAR" => rear ?? fallback, "SIDE" => side ?? fallback, _ => null };
            if (value is not { } v || !double.IsFinite(v) || v < 0) return null;
            result[i] = v;
        }
        return result;
    }

    /// <summary>
    /// Roles for the envelope request: one entry per edge of the boundary ring stored in <paramref name="landJson"/>
    /// (<c>boundary.exterior</c>, the ring the Python envelope indexes edges by). The frame lists its edges in its own order,
    /// so each ring edge is matched to a reviewed frame edge by coordinates, exactly as generation does; the order of the frame
    /// edges, the first vertex of the ring and its winding make no difference.
    /// </summary>
    public static IReadOnlyList<string> EnvelopeEdgeRoles(string landJson, string? frameJson, IReadOnlyDictionary<Guid, string> reviewedRoles)
    {
        ArgumentNullException.ThrowIfNull(landJson);
        ArgumentNullException.ThrowIfNull(reviewedRoles);
        if (frameJson is null) return [];
        var ring = ExteriorOf(landJson);
        var frame = ReadFrame(frameJson, reviewedRoles);
        return ring.Count < 3 || frame.Edges.Count == 0 ? [] : EdgeRoles(ring, frame.Edges);
    }

    /// <summary>The exterior ring of a stored land (<c>boundary.exterior</c> with x/y points); empty when absent.</summary>
    public static IReadOnlyList<CoordinatePointDto> ExteriorOf(string landJson)
    {
        using var document = JsonDocument.Parse(landJson);
        if (!document.RootElement.TryGetProperty("boundary", out var boundary)
            || !boundary.TryGetProperty("exterior", out var exterior) || exterior.ValueKind != JsonValueKind.Array)
            return [];
        return [.. exterior.EnumerateArray().Select(p => new CoordinatePointDto { X = p.GetProperty("x").GetDouble(), Y = p.GetProperty("y").GetDouble() })];
    }

    /// <summary>The calculation-frame CRS and the reviewed edges stored with a land revision.</summary>
    public sealed record FrameRead(string? Crs, IReadOnlyList<LandEdge> Edges);

    /// <summary>Reads <c>frame.crs</c> and <c>edges</c> from a stored land frame; an edge without a customer review is UNASSIGNED.</summary>
    public static FrameRead ReadFrame(string? frameJson, IReadOnlyDictionary<Guid, string> reviewedRoles)
    {
        string? crs = null;
        var edges = new List<LandEdge>();
        if (frameJson is null) return new FrameRead(null, edges);
        using var document = JsonDocument.Parse(frameJson);
        var root = document.RootElement;
        if (root.TryGetProperty("frame", out var f) && f.TryGetProperty("crs", out var c) && c.ValueKind == JsonValueKind.String)
            crs = c.GetString();
        if (root.TryGetProperty("edges", out var list) && list.ValueKind == JsonValueKind.Array)
        {
            static double[] P(JsonElement v) => v.EnumerateArray().Select(x => x.GetDouble()).ToArray();
            foreach (var e in list.EnumerateArray())
            {
                var id = e.GetProperty("edgeId").GetGuid();
                edges.Add(new LandEdge(id, P(e.GetProperty("start")), P(e.GetProperty("end")), e.GetProperty("lengthM").GetDouble(),
                    e.GetProperty("gridBearingDeg").GetDouble(), reviewedRoles.GetValueOrDefault(id, "UNASSIGNED"), null));
            }
        }
        return new FrameRead(crs, edges);
    }

    /// <summary>Grid north of a projected map frame. A boundary measured on its own grid ("LOCAL") has no north.</summary>
    public static double? GridNorthBearing(string? frameCrs) =>
        string.IsNullOrWhiteSpace(frameCrs) || frameCrs.Equals("LOCAL", StringComparison.OrdinalIgnoreCase) ? null : 0.0;

    private static bool Matches(LandEdge edge, CoordinatePointDto a, CoordinatePointDto b) =>
        edge.Start.Length == 2 && edge.End.Length == 2
        && ((Near(edge.Start, a) && Near(edge.End, b)) || (Near(edge.Start, b) && Near(edge.End, a)));

    private static bool Near(double[] p, CoordinatePointDto q) =>
        Math.Abs(p[0] - q.X) <= MatchToleranceM && Math.Abs(p[1] - q.Y) <= MatchToleranceM;

    private static bool Same(CoordinatePointDto p, CoordinatePointDto q) => p.X == q.X && p.Y == q.Y;
}
